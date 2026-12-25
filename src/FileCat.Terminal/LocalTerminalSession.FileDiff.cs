using FileCat.Core.Commands;
using FileCat.Core.Archives;
using FileCat.Core.Compare;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Archives;

namespace FileCat.Terminal;

/// <summary>I (or Ctrl+I where available): a read-only comparison of two ordinary files.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record TextHunk(DiffKind Kind, int LeftStart, int LeftCount, int RightStart, int RightCount,
        bool TerminatorOnly = false);

    private sealed record ByteSample(long Offset, byte[] Left, byte[] Right);

    private sealed record FileDiffData(BinaryDiffResult Binary, IReadOnlyList<ByteSample> Samples,
        TextSide? LeftText, TextSide? RightText, IReadOnlyList<TextHunk> TextHunks,
        bool Approximate, bool Heuristic, LocalizedText? TextProblem);

    private sealed class FileDiffScreen(ItemRef left, ItemRef right, string leftPath, string rightPath)
    {
        /// <summary>Whether a tab's start shows its marker (C, H-08).</summary>
        internal bool ShowControls;
        internal ItemRef Left { get; } = left;
        internal ItemRef Right { get; } = right;
        internal string LeftPath { get; } = leftPath;
        internal string RightPath { get; } = rightPath;
        internal CancellationTokenSource Stop { get; } = new();
        internal FileDiffData? Data;
        internal LocalizedText? Problem;
        internal volatile LocalizedText Stage = ViewersMsg.OpeningSelectedFilesText;
        internal long Scanned;
        internal bool Hex;
        internal bool Paths;
        internal int HunkIndex;
        internal int LineOffset;
        internal int Column;

        /// <summary>The hunk rows the last frame drew: Page Up and Down step by them, so no row is skipped.</summary>
        internal int PageRows = 1;

        /// <summary>A refusal from a key on this page, shown here until the next key; never a panel's message.</summary>
        internal LocalizedText? Notice;

        /// <summary>The first line of a run's bytes on screen in hex mode.</summary>
        internal int HexRow;

        /// <summary>The widest line of a hunk in screen cells, as drawn (escaped), cached per hunk.</summary>
        internal (int Hunk, int Cells, int TabStop, bool Controls) Widest = (-1, 0, 0, false);
    }

    // Each run's bytes with eight around it, up to 4 KiB, for the first 128 runs (a megabyte at most); later runs keep 32
    // bytes. Hex mode pages through them: a fixed 32-byte sample hid most of a run, unsaid (the fourteenth review).
    private const int HexSampleRuns = 128, HexSampleBytes = 4096;

    private FileDiffScreen? _fileDiff;

    private static List<ItemRef> MarkedCompareFiles(ListingModel listing)
    {
        if (listing.MarkedCount == 0) return [];
        var selected = listing.GetSelection(includeHiddenMarks: false);
        try { return selected.Where(item => item.Kind == EntryKind.File).Take(3).ToList(); }
        finally { ItemSources.Release(selected); }
    }

    private static ItemRef? FocusedCompareFile(ListingModel listing) =>
        listing.TryGetFocused(out var entry) && entry.Kind == EntryKind.File
            ? listing.GetItemRef(listing.FocusedStoreIndex) : null;

    private static ItemRef? NamesakeCompareFile(ListingModel listing, string name)
    {
        int index = listing.FindStoreIndex(name);
        if (index < 0) index = listing.FindStoreIndexIgnoringCase(name);
        return index >= 0 && listing.Store[index].Kind == EntryKind.File ? listing.GetItemRef(index) : null;
    }

    private void OpenFileDiff() => OpenFileDiff(pathsChecked: false);

    private void OpenFileDiff(bool pathsChecked)
    {
        if (_foregroundLost || ExitPending()) return;
        if (Active.State != ListingState.Complete || Active.IsRefreshing || Active.Issues.Count != 0)
        { _status = ViewersMsg.WaitCompleteSourceListingBeforeComparingText; return; }
        var marked = MarkedCompareFiles(Active);
        if (marked.Count > 2)
        { _status = ViewersMsg.MarkExactlyTwoFilesOneHereText; return; }
        ItemRef? left, right;
        if (marked.Count == 2) { left = marked[0]; right = marked[1]; }
        else
        {
            left = marked.Count == 1 ? marked[0] : FocusedCompareFile(Active);
            if (left is null)
            { _status = ViewersMsg.FocusFileMarkTwoFilesCtrlF10Text(); return; }
            if (Target.State != ListingState.Complete || Target.IsRefreshing || Target.Issues.Count != 0)
            { _status = ViewersMsg.WaitOtherPanelsCompleteListingBeforeText; return; }
            var otherMarks = MarkedCompareFiles(Target);
            if (otherMarks.Count > 1)
            { _status = ViewersMsg.MarkOneFileOtherPanelUnmarkText; return; }
            right = otherMarks.Count == 1 ? otherMarks[0] : NamesakeCompareFile(Target, left.Name);
            if (right is null || right.Equals(left)) right = FocusedCompareFile(Target);
            if (right is null || right.Equals(left))
            { _status = ViewersMsg.NoDistinctFileSelectedOtherPanelText; return; }
        }
        if (left.Equals(right))
        { _status = ViewersMsg.ChooseTwoDistinctFilesToCompareText; return; }
        if ((left.Flags & EntryFlags.Link) != 0 || (right.Flags & EntryFlags.Link) != 0)
        { _status = ViewersMsg.FileComparisonDoesNotFollowLinksText; return; }
        if ((left.Flags & (EntryFlags.Unavailable | EntryFlags.Offline | EntryFlags.Protected)) != 0 ||
            (right.Flags & (EntryFlags.Unavailable | EntryFlags.Offline | EntryFlags.Protected)) != 0)
        { _status = ViewersMsg.OneSelectedFileUnavailableProtectedChooseText; return; }
        // A local file's refusal stats its path: both are read off the loop, one after the other, and the diff opens when
        // they pass (review round 3, past pages #3's list).
        string? leftPath = left.Parent.IsFileSystem ? left.FileSystemPath : null;
        string? rightPath = right.Parent.IsFileSystem ? right.FileSystemPath : null;
        if (!pathsChecked && (leftPath ?? rightPath) is { } first)
        {
            Action open = () => OpenFileDiff(pathsChecked: true);
            WhenPanelPathAllowed(first, leftPath is not null && rightPath is not null ? () => WhenPanelPathAllowed(rightPath, open) : open);
            return;
        }
        var leftRefusal = pathsChecked && leftPath is not null ? null : FileDiffRefusal(left);
        var rightRefusal = pathsChecked && rightPath is not null ? null : FileDiffRefusal(right);
        if ((leftRefusal ?? rightRefusal) is { } refusal) { _status = refusal; return; }
        CloseFileDiff();
        var screen = _fileDiff = new FileDiffScreen(left, right, FileDiffPath(left), FileDiffPath(right));
        _page = Page.FileDiff;
        // A panel message belongs to the panels: "Nothing was deleted." followed the diff open and back (the sixteenth review).
        _status = null;
        _ = PrepareFileDiffAsync(screen);
    }

    private LocalizedText? FileDiffRefusal(ItemRef item) => item.Parent.IsFileSystem
        ? item.FileSystemPath is { } path ? _paths.Refusal(path) : ViewersMsg.ThisLocalFileHasNoCompleteText
        : _remote?.Owns(item.Parent) == true ? LocationRefusal(item.Parent)
        : IsDirectArchiveMember(item)
            ? item.ArchiveSourceToken is null || item.ArchiveSourceIdentity is null
                ? ViewersMsg.ThisArchiveListingHasNoStableText
                : item.Size is < 0 or > 64L * 1024 * 1024
                    ? ViewersMsg.ArchiveComparisonReadsMembersUpToText(64L << 20)
                    : null
            : ViewersMsg.OpenOrdinaryFileFromLocalFolderText;

    private static bool IsDirectArchiveMember(ItemRef item) =>
        item.Parent.Scheme is Schemes.Zip or Schemes.Archive && item.Parent.Container?.IsFileSystem == true;

    private void VerifyComparedArchive(ItemRef item, CancellationToken ct)
    {
        if (!IsDirectArchiveMember(item)) return;
        string path = item.Parent.Container!.Path;
        var provider = _providers.For(item.Parent);
        string? identity = provider switch
        {
            ZipProvider zip => zip.GetSourceIdentity(path),
            ArchiveProvider archive => archive.GetSourceIdentity(path),
            _ => null,
        };
        if (identity is null || identity != item.ArchiveSourceIdentity ||
            !SourceChangeToken.Holds(SourceChangeToken.FromPath(path), item.ArchiveSourceToken) ||
            provider is not ISelectedSourceReview selected || !selected.MatchesSelectedSources([item], ct))
            throw Fault.New<IOException>(ViewersMsg.ArchiveSelectedMemberChangedSinceItsText);
    }

    private string FileDiffPath(ItemRef item) => item.FileSystemPath ??
        _providers.For(item.Parent).GetDisplayPath(item.Parent).TrimEnd('/') + "/" + item.Name;

    private async Task PrepareFileDiffAsync(FileDiffScreen screen)
    {
        try
        {
            var data = await Task.Run(() => CompareOpenedFiles(screen), screen.Stop.Token).ConfigureAwait(false);
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_fileDiff, screen)) return;
                screen.Data = data;
                screen.Hex = data.LeftText is null || data.RightText is null;
                Changed?.Invoke();
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            NotSupportedException or ArgumentException)
        {
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_fileDiff, screen)) return;
                screen.Problem = ErrorText.ForPeople(ex);
                Changed?.Invoke();
            });
        }
        finally { screen.Stop.Dispose(); }
    }

    private FileDiffData CompareOpenedFiles(FileDiffScreen screen)
    {
        var ct = screen.Stop.Token;
        ct.ThrowIfCancellationRequested();
        if (screen.Left.Parent.IsFileSystem && !SourcePathReview.MatchesSelectionMetadata(screen.Left, _jobs.FileOperations) ||
            screen.Right.Parent.IsFileSystem && !SourcePathReview.MatchesSelectionMetadata(screen.Right, _jobs.FileOperations))
            throw Fault.New<IOException>(ViewersMsg.SelectedFileChangedSinceItsPanelText);
        VerifyComparedArchive(screen.Left, ct);
        VerifyComparedArchive(screen.Right, ct);
        using var left = OpenComparedSource(screen.Left);
        using var right = OpenComparedSource(screen.Right);
        var leftRevision = CheckedCompareRevision(left, screen.Left);
        var rightRevision = CheckedCompareRevision(right, screen.Right);
        screen.Stage = ViewersMsg.ComparingEveryByteText;
        var binary = BinaryDiff.Compare(left, right, ct, scanned => Volatile.Write(ref screen.Scanned, scanned));
        TextSide? leftText = null, rightText = null;
        IReadOnlyList<TextHunk> hunks = [];
        bool approximate = false, heuristic = false;
        LocalizedText? textProblem = null;
        if (left.Length <= TextSide.MaxBytes && right.Length <= TextSide.MaxBytes &&
            !LooksBinary(left) && !LooksBinary(right))
        {
            try
            {
                screen.Stage = ViewersMsg.AligningTextLinesText;
                leftText = TextSide.Load(left, ct);
                rightText = TextSide.Load(right, ct);
                var text = TextDiff.Compare(leftText.Lines, rightText.Lines, ct: ct);
                hunks = TextHunks(leftText, rightText, text);
                approximate = text.Approximate;
                heuristic = text.Heuristic;
            }
            catch (InvalidDataException ex)
            {
                leftText = rightText = null;
                textProblem = ErrorText.ForPeople(ex);
            }
        }
        else textProblem = left.Length > TextSide.MaxBytes || right.Length > TextSide.MaxBytes
            ? ViewersMsg.TextDiffLimitedToSizePerText(64L << 20)
            : ViewersMsg.AtLeastOneFileLooksBinaryText;
        screen.Stage = ViewersMsg.PreparingHexSamplesText;
        var samples = binary.Ranges.Select((range, index) =>
        {
            ct.ThrowIfCancellationRequested();
            // Up to 4 KiB of the run itself, with eight bytes of context before and after it.
            long start = Math.Max(0, range.Offset - 8);
            int count = (int)Math.Min((index < HexSampleRuns ? HexSampleBytes : 32) + range.Offset - start,
                range.Offset - start + range.Length + 8);
            return new ByteSample(start, ReadSample(left, start, count), ReadSample(right, start, count));
        }).ToArray();
        ct.ThrowIfCancellationRequested();
        if (left.GetRevision() != leftRevision || right.GetRevision() != rightRevision ||
            IsDirectArchiveMember(screen.Left) && left.Length != screen.Left.Size ||
            IsDirectArchiveMember(screen.Right) && right.Length != screen.Right.Size ||
            left is IHeldContentSource { } leftHeld && !leftHeld.IsStillNamed() ||
            right is IHeldContentSource { } rightHeld && !rightHeld.IsStillNamed())
            throw Fault.New<IOException>(ViewersMsg.ComparedFileChangedMovedWhileItText);
        VerifyComparedArchive(screen.Left, ct);
        VerifyComparedArchive(screen.Right, ct);
        return new FileDiffData(binary, samples, leftText, rightText, hunks, approximate, heuristic, textProblem);
    }

    private IContentSource OpenComparedSource(ItemRef item) => item.Parent.IsFileSystem
        ? HeldContentSource.Open(item.FileSystemPath!)
        : _remote?.Owns(item.Parent) == true
            ? _providers.For(item.Parent).OpenContent(item) ?? throw Fault.New<IOException>(ViewersMsg.ServerDidNotOpenSelectedFileText)
            : IsDirectArchiveMember(item)
                ? _providers.For(item.Parent).OpenContent(item) ?? throw Fault.New<IOException>(ViewersMsg.ArchiveDidNotOpenSelectedMemberText)
            : throw Fault.New<IOException>(ViewersMsg.ThisProviderHasNoQualifiedFileText);

    private static ContentRevision? CheckedCompareRevision(IContentSource source, ItemRef item)
    {
        if (IsDirectArchiveMember(item))
        {
            if (source.Length != item.Size)
                throw Fault.New<IOException>(ViewersMsg.ArchiveMembersLengthChangedSinceItText);
            return source.GetRevision();
        }
        var revision = source.GetRevision() ?? throw Fault.New<IOException>(ViewersMsg.ComparedFilesRevisionUnavailableText);
        if (!item.Parent.IsFileSystem && (item.Size >= 0 && revision.Length != item.Size ||
            item.Modified > 0 && revision.ModifiedTicks != item.Modified))
            throw Fault.New<IOException>(ViewersMsg.ServerFileChangedSinceItListedText);
        return revision;
    }

    private static bool LooksBinary(IContentSource source)
    {
        Span<byte> prefix = stackalloc byte[4096];
        int read = source.Read(0, prefix);
        return TextDecoding.Detect(prefix[..read]).LooksBinary;
    }

    private static byte[] ReadSample(IContentSource source, long offset, int wanted)
    {
        int count = (int)Math.Min(wanted, Math.Max(0, source.Length - offset));
        var sample = new byte[count];
        for (int done = 0; done < count;)
        {
            int n = source.Read(offset + done, sample.AsSpan(done));
            if (n <= 0) throw Fault.New<IOException>(ViewersMsg.ComparedFileEndedWhileItsHexText);
            done += n;
        }
        return sample;
    }

    private static IReadOnlyList<TextHunk> TextHunks(TextSide left, TextSide right, TextDiffResult result)
    {
        var hunks = new List<TextHunk>();
        foreach (var block in result.Blocks)
        {
            if (block.Kind != DiffKind.Equal)
            { hunks.Add(new TextHunk(block.Kind, block.LeftStart, block.LeftCount, block.RightStart, block.RightCount)); continue; }
            for (int i = 0; i < block.LeftCount; i++)
                if (TextDiff.TerminatorDiffers(left, block.LeftStart + i, right, block.RightStart + i))
                    hunks.Add(new TextHunk(DiffKind.Changed, block.LeftStart + i, 1, block.RightStart + i, 1, true));
        }
        return hunks;
    }

    private void FileDiffKey(KeyChord key)
    {
        // N (Shift+n) goes back a hunk as in the viewer (L-39); every other key here comes without modifiers.
        bool back = key == new KeyChord("N", KeyMods.Shift);
        if (_fileDiff is not { } screen || key.Mods != KeyMods.None && !back) return;
        screen.Notice = null;
        if (key.Key == "Escape")
        {
            if (screen.Paths) { screen.Paths = false; return; }
            CloseFileDiff();
            return;
        }
        if (key.Key == "P") { screen.Paths = !screen.Paths; return; }
        if (screen.Data is not { } data) return;
        if (key.Key is "Tab" or "B" or "T")
        {
            bool hex = key.Key == "B" || key.Key == "Tab" && !screen.Hex;
            if (!hex && data.LeftText is null)
            { screen.Notice = ViewersMsg.ThisPairHasNoTextViewText; return; }
            screen.Hex = hex;
            screen.HunkIndex = screen.LineOffset = screen.Column = screen.HexRow = 0;
            return;
        }
        int count = screen.Hex ? data.Binary.Ranges.Count : data.TextHunks.Count;
        switch (key.Key)
        {
            // Each hunk starts at its left edge: a pan kept from the last hunk blanked rows with no sign (the thirteenth review).
            // n goes on to the next hunk and N back, as in the viewer (L-39); p stays Paths, which file diff gave it first.
            case "N" when back:
            case "Up" or "K":
                screen.HunkIndex = Math.Max(0, screen.HunkIndex - 1); screen.LineOffset = screen.Column = screen.HexRow = 0; break;
            case "Down" or "J" or "F" or "N":
                screen.HunkIndex = Math.Min(Math.Max(0, count - 1), screen.HunkIndex + 1); screen.LineOffset = screen.Column = screen.HexRow = 0; break;
            case "Home": screen.HunkIndex = screen.LineOffset = screen.Column = screen.HexRow = 0; break;
            case "End": screen.HunkIndex = Math.Max(0, count - 1); screen.LineOffset = screen.Column = screen.HexRow = 0; break;
            // By the rows the frame drew: stepping by more skipped two rows of every page (the twelfth review). In hex
            // mode they page through the run's bytes.
            case "PageUp" when screen.Hex: screen.HexRow = Math.Max(0, screen.HexRow - Math.Max(1, screen.PageRows)); break;
            case "PageDown" when screen.Hex: screen.HexRow += Math.Max(1, screen.PageRows); break;
            case "PageUp": screen.LineOffset = Math.Max(0, screen.LineOffset - Math.Max(1, screen.PageRows)); break;
            case "PageDown": screen.LineOffset += Math.Max(1, screen.PageRows); break;
            case "Left": screen.Column = Math.Max(0, screen.Column - 16); break;
            // Tab markers on or off (H-08).
            case "C": screen.ShowControls = !screen.ShowControls; break;
            case "Right": screen.Column += 16; break;
        }
    }

    private void CloseFileDiff()
    {
        if (_fileDiff is { } screen)
        {
            try { screen.Stop.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        _fileDiff = null;
        ClosePage(Page.FileDiff);
    }

    private void DrawFileDiff(TerminalFrame frame)
    {
        if (_fileDiff is not { } screen) return;
        frame.PutTitle(ViewersMsg.FileDiffTitleText(screen.Hex ? DiffView.Hex : DiffView.Text));
        LocalizedText leftLabel = ViewersMsg.LeftFileLabelText, rightLabel = ViewersMsg.RightFileLabelText;
        int column = Widest(leftLabel, rightLabel) + 1;
        if (screen.Paths)
        {
            IEnumerable<TerminalLine> Whole(LocalizedText label, string path) =>
                TerminalText.Wrap(((TerminalLine)label).Pad(column) + TerminalText.PathEvidence(path), Math.Max(20, _width - 1));
            TerminalLine[] paths = [.. Whole(leftLabel, screen.LeftPath), .. Whole(rightLabel, screen.RightPath)];
            for (int i = 0; i < paths.Length && i < _height - 4; i++) frame.Put(2 + i, 0, paths[i], tone: FrameTone.Target);
            frame.Put(_height - 1, 0, ViewersMsg.PEscBackToDiffText(), tone: FrameTone.Accent);
            return;
        }
        PutPathEnd(frame, 2, leftLabel, column, TerminalText.PathEvidence(screen.LeftPath), spare: 0);
        PutPathEnd(frame, 3, rightLabel, column, TerminalText.PathEvidence(screen.RightPath), FrameTone.Target, spare: 0);
        if (screen.Problem is { } problem)
        {
            foreach (var (i, line) in TerminalText.WordWrap(ViewersMsg.CannotCompareDetailText(problem), Math.Max(20, _width - 1), _height - 8).Index())
                frame.Put(6 + i, 0, line, tone: FrameTone.Warning);
            // Ctrl+R only repaints here: the refresh is the panels' (L-51).
            frame.Put(_height - 1, 0, ViewersMsg.EscBackCtrlRPanelsRefreshesThemText(), tone: FrameTone.Accent);
            return;
        }
        if (screen.Data is not { } data)
        {
            frame.Put(6, 0, screen.Stage, tone: FrameTone.Muted);
            if (Volatile.Read(ref screen.Scanned) > 0)
                frame.Put(7, 0, ViewersMsg.SizeReadSoFarText(Volatile.Read(ref screen.Scanned)), tone: FrameTone.Muted);
            frame.Put(_height - 1, 0, ViewersMsg.ComparingHeldFilesEscCancelText(), tone: FrameTone.Accent);
            return;
        }
        int count = screen.Hex ? data.Binary.Ranges.Count : data.TextHunks.Count;
        // Keys on one row where they fit, else two, so Pan stays named at 60 columns. Pan is named only where the hunk
        // has a line wider than the screen (it was named where nothing could pan, the fourteenth review); hex mode pages
        // through its run.
        // The rows' own room decides it, a line-ending hunk's "[CRLF]" included (the fifteenth review found Pan unnamed there).
        bool pans = !screen.Hex && count > 0 && WidestCells(screen, data, Math.Clamp(screen.HunkIndex, 0, count - 1)) >
            TextRoom - (data.TextHunks[Math.Clamp(screen.HunkIndex, 0, count - 1)].TerminatorOnly ? 8 : 0);
        // Tab is named only where there is a text side to switch to: a binary pair named a key that did nothing.
        bool text = data.LeftText is not null && data.RightText is not null;
        // Both modes read alike at one width: J/K and wide gaps only where the widest text footer fits. n/N step as in the
        // viewer (L-39), and C marks tabs in the text (H-08); where the row is short they give way first, as Help names them.
        var panning = ViewersMsg.PanningTextDiffKeys();
        bool wide = _width >= TerminalText.Width(panning[0]);
        LocalizedText Row(IReadOnlyList<LocalizedText> steps) => FitKeys(_width, wide ? steps : [.. steps.Skip(1)]);
        LocalizedText[] keys = screen.Hex ? [Row(text ? ViewersMsg.HexDiffKeys() : ViewersMsg.BinaryDiffKeys())]
            : !pans ? [Row(ViewersMsg.TextDiffKeys())]
            : TerminalText.Width(panning[^1]) <= _width ? [FitKeys(_width, panning)]
            : [FitKeys(_width, ViewersMsg.PanningDiffMoveKeys()), FitKeys(_width, ViewersMsg.PanningDiffModeKeys())];
        // A refusal from a key here ("This pair has no text view") shows here, not later on the panels; a panel message, a
        // job's result included, is never drawn here as a warning (the sixteenth review).
        if (screen.Notice is { } notice) frame.Put(1, 0, notice, limit: _width, tone: FrameTone.Warning);
        var state = data.Binary.Equal ? ViewersMsg.FilesByteIdenticalText : !data.Binary.RangesTruncated
            ? ViewersMsg.BytesDifferInRunsText(data.Binary.Ranges.Count)
            : FitKeys(_width, ViewersMsg.BytesDifferInMoreRuns(data.Binary.Ranges.Count, BinaryDiff.MaxRanges));
        frame.Put(5, 0, state, limit: _width, tone: data.Binary.Equal ? FrameTone.Success : FrameTone.Warning);
        // A note wraps onto the free row under it rather than being cut: "hex diff covers the compl..." at 60 columns.
        void Note(LocalizedText text, FrameTone tone)
        {
            var lines = TerminalText.WordWrap(text, Math.Max(20, _width - 1), 2);
            for (int i = 0; i < lines.Length; i++) frame.Put(6 + i, 0, lines[i], limit: _width, tone: tone);
        }
        if (!screen.Hex)
            Note(data.Approximate ? ViewersMsg.TextAlignmentIncompleteText : data.Heuristic ? ViewersMsg.TextAlignmentHeuristicText
                : ViewersMsg.TextHunksCountedText(data.TextHunks.Count),
                data.Approximate ? FrameTone.Warning : FrameTone.Muted);
        else if (data.TextProblem is { } why) Note(why, FrameTone.Muted);
        if (count == 0)
        {
            frame.Put(8, 0, screen.Hex ? ViewersMsg.NoDifferingByteRunsText :
                data.Binary.Equal ? ViewersMsg.NoDifferingTextLinesText : ViewersMsg.TextLinesMatchByteDifferencesVisibleText,
                tone: FrameTone.Success);
        }
        else
        {
            int selected = Math.Clamp(screen.HunkIndex, 0, count - 1);
            // A text hunk says which of its lines are on screen, as the evidence pages do, and how far it is panned. Hex
            // mode counts the differing runs its keys move through.
            var where = screen.Hex ? DrawHexHunk(frame, screen, data, selected, _height - keys.Length)
                : DrawTextHunk(frame, screen, data, selected);
            frame.Put(8, 0, TerminalText.InRow(3, ViewersMsg.HunkPositionText(screen.Hex ? DiffPart.Run : DiffPart.Hunk, selected + 1, count), where),
                tone: FrameTone.Mark);
        }
        for (int row = 0; row < keys.Length; row++)
            frame.Put(_height - keys.Length + row, 0, keys[row], tone: FrameTone.Accent);
    }

    /// <summary>Draws a text hunk's rows from its line offset and returns which of them are shown ("Lines 1-6/40").</summary>
    private TerminalLine DrawTextHunk(TerminalFrame frame, FileDiffScreen screen, FileDiffData data, int index)
    {
        var hunk = data.TextHunks[index];
        var kind = hunk.TerminatorOnly ? ViewersMsg.LineEndingChangeText : ViewersMsg.HunkKindWordsText(hunk.Kind);
        frame.Put(9, 0, TerminalText.InRow(2, kind, ViewersMsg.LeftLinesText(hunk.LeftStart + 1, hunk.LeftCount),
            ViewersMsg.RightLinesText(hunk.RightStart + 1, hunk.RightCount)), limit: _width, tone: FrameTone.Warning);
        int total = hunk.LeftCount + hunk.RightCount;
        int rows = Math.Max(1, _height - 12);
        // The last page is full: an unclamped offset left one row on screen, and each extra Page Down needed a Page Up.
        screen.PageRows = rows;
        screen.LineOffset = Math.Clamp(screen.LineOffset, 0, Math.Max(0, total - rows));
        int first = screen.LineOffset;
        // Pan no further than the hunk's widest line leaves on screen, counted in the cells drawn: expanded tabs, escapes and
        // wide characters make lines wider than their length, and the pan stopped short of their ends (the fourteenth
        // review). Each Right past the end had needed a Left back.
        int room = TextRoom - (hunk.TerminatorOnly ? 8 : 0);
        screen.Column = Math.Clamp(screen.Column, 0, Math.Max(0, WidestCells(screen, data, index) - room));
        for (int row = 0; row < rows && first + row < total; row++)
        {
            int ordinal = first + row;
            bool left = ordinal < hunk.LeftCount;
            int line = left ? hunk.LeftStart + ordinal : hunk.RightStart + ordinal - hunk.LeftCount;
            var side = left ? data.LeftText! : data.RightText!;
            string prefix = $"{(left ? '<' : '>')} {TerminalText.PadCellStart(Fmt.Number(line + 1), 7)}  ";
            string ending = LineEndingName(side.Terminators[line]);
            // File content as itself (H-08); the left side in the removed role, the right in the added one.
            var spans = new List<(int Start, int Length)>();
            string shown = TerminalText.ContentEvidence(side.Lines[line], spans, _tabStop, 0, screen.ShowControls);
            string body = TerminalText.Cell(prefix + TerminalText.PanCells(shown, screen.Column, room) +
                (hunk.TerminatorOnly ? "  [" + ending + "]" : ""), _width);
            frame.Put(10 + row, 0, body, tone: left ? FrameTone.Warning : FrameTone.Success);
            // Each escape where PanCells put it: a text cell c shows at c - Column, the first behind '‹' when cut on the
            // left, the last behind '›' when cut on the right.
            int origin = TerminalText.Width(prefix), contentCells = TerminalText.Width(shown);
            bool cutLeft = screen.Column > 0 && TerminalText.SliceCells(shown, 0, Math.Min(screen.Column, contentCells)).Trim().Length > 0;
            int last = contentCells > screen.Column + room ? room - 1 : room;
            foreach (var (spanStart, spanLength) in spans)
            {
                int cell = TerminalText.Width(shown[..spanStart]) - screen.Column;
                int cells = spanLength;
                int leftmost = cutLeft ? 1 : 0;
                if (cell < leftmost) { cells -= leftmost - cell; cell = leftmost; }
                cells = Math.Min(cells, last - cell);
                if (cells > 0)
                    frame.Put(10 + row, origin + cell, TerminalText.SliceCells(body, origin + cell, cells), tone: FrameTone.Escape);
            }
        }
        return TerminalText.InRow(3, ArchivesMsg.LinePositionsText(Math.Min(total, first + 1), Math.Min(total, first + rows), total),
            screen.Column > 0 ? ViewersMsg.PannedByText(screen.Column) : null);
    }

    /// <summary>The name of what ends a line, or of the file's end, which ends the last one.</summary>
    [return: Technical]
    private static string LineEndingName(string terminator) => terminator switch { "\r\n" => "CRLF", "\n" => "LF", "\r" => "CR", _ => "EOF" };

    /// <summary>The cells a text hunk's line content has on screen, beside its prefix.</summary>
    // The row's last cell stays free where wide ambiguous characters need it (M-66).
    private int TextRoom => Math.Max(1, TerminalText.RowRoom(_width) - 11);

    /// <summary>
    /// The widest line of a text hunk in the cells it is drawn in (H-08: tabs expanded, each escape its cells), cached for
    /// the hunk, the tab stops and the tab markers.
    /// </summary>
    private int WidestCells(FileDiffScreen screen, FileDiffData data, int index)
    {
        if (screen.Widest is var (hunkIndex, cells, tabStop, controls) && hunkIndex == index && tabStop == _tabStop &&
            controls == screen.ShowControls)
            return cells;
        var hunk = data.TextHunks[index];
        int widest = 0;
        for (int i = 0; i < hunk.LeftCount; i++)
            widest = Math.Max(widest, ContentCells(data.LeftText!.Lines[hunk.LeftStart + i], screen.ShowControls));
        for (int i = 0; i < hunk.RightCount; i++)
            widest = Math.Max(widest, ContentCells(data.RightText!.Lines[hunk.RightStart + i], screen.ShowControls));
        screen.Widest = (index, widest, _tabStop, screen.ShowControls);
        return widest;
    }

    private int ContentCells(string line, bool showControls) =>
        TerminalText.Width(TerminalText.ContentEvidence(line, null, _tabStop, 0, showControls));

    /// <summary>
    /// A run's bytes from its line offset, every differing byte marked, and which lines are shown ("Lines 1-3/9"). The
    /// sample holds up to 4 KiB of the run with eight bytes around it; a longer run says how much of it is shown.
    /// </summary>
    private TerminalLine DrawHexHunk(TerminalFrame frame, FileDiffScreen screen, FileDiffData data, int index, int end)
    {
        var range = data.Binary.Ranges[index];
        var sample = data.Samples[index];
        int length = Math.Max(sample.Left.Length, sample.Right.Length);
        bool partial = sample.Offset + length < range.Offset + range.Length;
        // How much of the run the sample holds, not counting the context before it: "first 4.0 KiB" was 4,088 bytes of
        // the run (the seventeenth review).
        LocalizedText run = ViewersMsg.DifferingBytesText(range.Length), at = LocalizedText.Of(MessageArg.Number(range.Offset, NumberStyle.Hex)),
            offset = ViewersMsg.OffsetInFileText(range.Offset);
        long inSample = sample.Offset + length - range.Offset;
        frame.Put(9, 0, partial
            ? FirstThatFits(TerminalText.InRow(2, offset, "·", run, "·", ViewersMsg.FirstSizeShownText(inSample)),
                TerminalText.InRow(2, offset, "·", run, "·", ViewersMsg.SizeShownText(inSample)),
                TerminalText.InRow(2, at, "·", run, "·", ViewersMsg.SizeShownText(inSample)), Fmt.Parts(at, run, ViewersMsg.SizeShownText(inSample)))
            : FirstThatFits(TerminalText.InRow(2, offset, "·", run), TerminalText.InRow(2, at, "·", run)), limit: _width, tone: FrameTone.Warning);
        // Every address has the digits of the larger file's last offset: past 4 GiB a ninth digit had shifted the row, and
        // the byte marks, drawn at fixed columns, covered the wrong digits (the fifteenth review).
        int digits = Math.Max(8, (Math.Max(1, Math.Max(data.Binary.LeftLength, data.Binary.RightLength)) - 1).ToString("X").Length);
        int perRow = _width >= 8 + digits + 48 ? 12 : 8;
        int total = Math.Max(1, (length + perRow - 1) / perRow), pairs = Math.Max(1, (end - 11) / 2);
        screen.PageRows = pairs;
        screen.HexRow = Math.Clamp(screen.HexRow, 0, Math.Max(0, total - pairs));
        for (int i = 0; i < pairs && screen.HexRow + i < total; i++)
            DrawHexPair(frame, 11 + 2 * i, sample, (screen.HexRow + i) * perRow, perRow, digits);
        return ArchivesMsg.LinePositionsText(screen.HexRow + 1, Math.Min(total, screen.HexRow + pairs), total);
    }

    /// <summary>
    /// One line of both files, each byte that differs marked in both columns of both rows: a warning bar in colour,
    /// reverse video without it, so the difference is not told by colour alone (the fourteenth review found none marked).
    /// </summary>
    private static void DrawHexPair(TerminalFrame frame, int row, ByteSample sample, int offset, int perRow, int digits)
    {
        // l10n: technical (an address in hexadecimal)
        string address = "0x" + (sample.Offset + offset).ToString("X" + digits, System.Globalization.CultureInfo.InvariantCulture);
        frame.Put(row, 0, HexSampleLine("L", address, sample.Left, offset, perRow), tone: FrameTone.Default);
        frame.Put(row + 1, 0, HexSampleLine("R", address, sample.Right, offset, perRow), tone: FrameTone.Target);
        for (int i = 0; i < perRow; i++)
        {
            int at = offset + i;
            bool inLeft = at < sample.Left.Length, inRight = at < sample.Right.Length;
            if (!inLeft && !inRight) break;
            if (inLeft && inRight && sample.Left[at] == sample.Right[at]) continue;
            var (hex, ascii) = HexColumns(digits, perRow, i);
            if (inLeft) MarkByte(row, sample.Left[at]);
            if (inRight) MarkByte(row + 1, sample.Right[at]);
            void MarkByte(int y, byte value)
            {
                frame.Put(y, hex, value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture), true, tone: FrameTone.Warning);
                frame.Put(y, ascii, value is >= 32 and <= 126 ? ((char)value).ToString() : ".", true, tone: FrameTone.Warning);
            }
        }
    }

    /// <summary>
    /// Where byte <paramref name="index"/> of a <see cref="HexSampleLine"/> is drawn, in its hex and its ASCII column: after
    /// the side, a space, the "0x" address of <paramref name="digits"/> digits and two spaces.
    /// </summary>
    internal static (int Hex, int Ascii) HexColumns(int digits, int perRow, int index) =>
        (6 + digits + 3 * index, 6 + digits + 3 * perRow + 1 + index);

    /// <summary>One side's bytes in hexadecimal and as ASCII, behind the side's letter and their address.</summary>
    [return: Technical]
    internal static string HexSampleLine(string side, string address, byte[] bytes, int offset, int perRow)
    {
        if (offset >= bytes.Length) return $"{side} {address}  EOF";
        var sample = bytes.AsSpan(offset, Math.Min(perRow, bytes.Length - offset));
        string hex = string.Join(' ', sample.ToArray().Select(value => value.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
        string ascii = new(sample.ToArray().Select(value => value is >= 32 and <= 126 ? (char)value : '.').ToArray());
        return $"{side} {address}  {TerminalText.PadCell(hex, perRow * 3 - 1)} |{ascii}|";
    }
}
