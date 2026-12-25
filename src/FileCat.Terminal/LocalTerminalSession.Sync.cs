using FileCat.Core.Commands;
using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Compare with subfolders, and the one-way synchronization reviewed from it (plan §16.2 through the shared planner).
/// Direction and Update/Mirror can change. Every proposed step is listed with its reason and can be included or left out.
/// Removals (Mirror only) go to the Trash unless permanent removal is chosen, and each one is bound to what was compared.
/// The chosen steps run as one sync group of ordinary jobs. Where this file system cannot replace a file bound to what was
/// compared (Linux and macOS, by the owner's policy), a file that differs is listed and kept.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class SyncReview(TreeCompareResult comparison, Location left, Location right, LocalizedText? overlap)
    {
        internal TreeCompareResult Comparison { get; } = comparison;
        internal Location Left { get; } = left;
        internal Location Right { get; } = right;
        internal LocalizedText? Overlap { get; } = overlap;
        internal bool SourceIsLeft = true;
        /// <summary>Bumped by every change of the plan: a submit acts only on the revision it was approved at (review round
        /// 4, #1).</summary>
        internal int Revision;
        /// <summary>Non-zero while a submit waits for TARGET's check: the plan keys wait too, and Esc cancels it.</summary>
        internal int SubmitPending;
        internal int SubmitGeneration;
        internal SyncMode Mode = SyncMode.Update;
        internal bool Permanent;

        /// <summary>The plan's paths that differ from another of its paths only in normalization (M-66, C-02).</summary>
        internal IReadOnlySet<string> Twins = new HashSet<string>();
        /// <summary>
        /// Enter was pressed on a plan that deletes permanently or replaces files without a recoverable copy: it waits for
        /// each word typed in turn (M-44), "delete" then "replace".
        /// </summary>
        internal bool Confirming;

        /// <summary>The words this approval asks for, and how many were typed so far.</summary>
        internal TypedWord[] Words = [];
        internal int WordIndex;

        internal TypedWord? Word => Words.Length == 0 ? null : Words[Math.Clamp(WordIndex, 0, Words.Length - 1)];
        /// <summary>The list rows the last frame drew: PgUp/PgDn step by them.</summary>
        internal int PageRows = 1;
        internal List<SyncItem> Items = [];
        internal int Index;
        internal LocalizedText? Problem;
        /// <summary>Whether files in the target can be replaced; otherwise changed files are kept (KeptChanged of them).</summary>
        internal bool Replaces = true;
        internal int KeptChanged;
    }

    private bool _compareSubfolders;
    private SyncReview? _sync;
    private CancellationTokenSource? _treeCompareStop;
    private string _treeCompareFolder = "";
    private int _treeCompareFolders;
    private long _treeCompareShownAt;

    private void StartTreeCompare(CompareCriteria criteria, TimeSpan tolerance)
    {
        if (_panels[0].Location is not { IsFileSystem: true } left || _panels[1].Location is not { IsFileSystem: true } right) return;
        var stop = _treeCompareStop = new CancellationTokenSource();
        _treeCompareFolder = "";
        _treeCompareFolders = 0;
        _nameChecks = null;
        ShowComparing();
        var files = _jobs.FileOperations;
        _ = Task.Factory.StartNew(async () =>
        {
            TreeCompareResult? result = null;
            LocalizedText? overlap = null, error = null;
            try
            {
                string? leftFinal = files.GetFinalPath(left.Path), rightFinal = files.GetFinalPath(right.Path);
                overlap = string.IsNullOrWhiteSpace(leftFinal) || string.IsNullOrWhiteSpace(rightFinal)
                    ? OperationsMsg.FinalPathsBothFoldersCouldNotText
                    : SyncPlanner.Overlap(left.Path, right.Path, path => path == left.Path ? leftFinal : rightFinal,
                        files.GetFileIdentity);
                result = await TreeCompare.CompareAsync(_providers, left, right, criteria, tolerance,
                    stop.Token, folder =>
                    {
                        Volatile.Write(ref _treeCompareFolder, folder);
                        Interlocked.Increment(ref _treeCompareFolders);
                        // Nothing else wakes the screen while folders are read: show progress a few times a second.
                        long now = Environment.TickCount64;
                        if (now - Interlocked.Read(ref _treeCompareShownAt) >= 250)
                        {
                            Interlocked.Exchange(ref _treeCompareShownAt, now);
                            _owner.TryPost(() => { if (!_disposed && _treeCompareStop == stop) Changed?.Invoke(); });
                        }
                    }, io: null, files,
                    reviewRemovals: overlap is null, names: NameEquivalence.For(_providers, ShowNameChecks)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ErrorText.ForPeople(ex); }
            _owner.Post(() => FinishTreeCompare(stop, result, left, right, overlap, error));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void FinishTreeCompare(CancellationTokenSource stop, TreeCompareResult? result, Location left, Location right, LocalizedText? overlap,
        LocalizedText? error)
    {
        if (_disposed || _treeCompareStop != stop) return;
        // The result, or why there is none, is drawn now: nothing else would wake the screen (the third review's N1).
        try { FinishTreeCompareCore(stop, result, left, right, overlap, error); }
        finally { Changed?.Invoke(); }
    }

    private void FinishTreeCompareCore(CancellationTokenSource stop, TreeCompareResult? result, Location left, Location right,
        LocalizedText? overlap, LocalizedText? error)
    {
        _treeCompareStop = null;
        if (error is not null) { CloseCompareForm(); _status = OperationsMsg.CompareFailedDetailText(error); return; }
        if (result is null) { CloseCompareForm(); _status = OperationsMsg.CompareStoppedNothingPlannedText; return; }
        // The Sync review takes the Comparing page's place wherever it is on the stack (C-01, H-07): while Help, Quit or
        // Operations covers it, what is shown stays, and the review is waiting when they close.
        bool shown = VisiblePage == Page.Comparing;
        if (!Become(Page.Comparing, Page.SyncReview))
        { _status = OperationsMsg.CompareFinishedAfterItsPageClosedText; return; }
        var review = _sync = new SyncReview(result, left, right, overlap);
        ProposeSync(review);
        // The compare started with Enter, the Sync review's own submitting key, so its Enter asks first (C-01).
        AskFirst(Page.SyncReview);
        if (!shown) _status = OperationsMsg.CompareFinishedReviewSynchronizationPlanText;
    }

    private void ProposeSync(SyncReview review)
    {
        var target = review.SourceIsLeft ? review.Right : review.Left;
        bool replaces = target.IsFileSystem && _jobs.FileOperations.CanReplaceReviewed(target.Path);
        review.Items = SyncPlanner.Propose(review.Comparison, review.SourceIsLeft, review.Mode, replaces);
        review.Revision++;
        // Two names that differ only in normalization look the same on screen: both show their code points (M-66).
        review.Twins = TerminalText.NormalizationTwins(review.Items.Select(item => item.Entry.RelativePath));
        review.Replaces = replaces;
        review.KeptChanged = replaces ? 0 : review.Items.Count(item => item.Action == SyncAction.None &&
            item.Entry.Kind is TreeDiffKind.LeftNewer or TreeDiffKind.RightNewer or TreeDiffKind.Different);
        review.Index = Math.Clamp(review.Index, 0, Math.Max(0, review.Items.Count - 1));
        review.Problem = null;
    }

    private void SyncReviewKey(KeyChord key, string? text)
    {
        if (_sync is not { } review) { ClosePage(Page.SyncReview); return; }
        // While TARGET is checked for a submit, the plan stays as it was approved: Esc cancels the submit, and no other key
        // acts. Space, D, M and P had changed what the pending submit then ran, without its typed words (review round 4, #1).
        if (review.SubmitPending != 0)
        {
            if (key == new KeyChord("Escape", KeyMods.None))
            {
                review.SubmitPending = 0;
                review.Problem = OperationsMsg.NothingSubmittedPlanAsItText;
            }
            return;
        }
        if (review.Confirming)
        {
            if (key == new KeyChord("Escape", KeyMods.None)) { review.Confirming = false; review.Problem = null; _field.Set("", 16); return; }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (review.Word is { } word && !Typed(FieldText, word))
                {
                    review.Problem = word == TypedWord.Replace ? SessionMsg.TypeWordThenPressEnterToReplaceTargetsText(WordToType(word))
                        : SessionMsg.TypeWordThenPressEnterToApproveText(WordToType(word));
                    return;
                }
                // Each word in turn: a plan that deletes permanently and replaces files asks for both (M-44).
                if (++review.WordIndex < review.Words.Length) { review.Problem = null; _field.Set("", 16); return; }
                review.Confirming = false;
                SubmitSync(review);
                return;
            }
            // The list still scrolls while the word is typed, so every DELETE row can be checked at the moment of approval.
            if (key.Mods == KeyMods.None && key.Key is "Up" or "Down" or "PageUp" or "PageDown")
            {
                int step = Math.Max(1, review.PageRows);
                review.Index = Math.Clamp(review.Index + key.Key switch { "Up" => -1, "Down" => 1, "PageUp" => -step, _ => step },
                    0, Math.Max(0, review.Items.Count - 1));
                return;
            }
            if (Edit(key, text)) review.Problem = null;
            return;
        }
        int count = review.Items.Count, page = Math.Max(1, review.PageRows);
        if (key == new KeyChord("Escape", KeyMods.None)) { _sync = null; ClosePage(Page.SyncReview); return; }
        if (key.Mods != KeyMods.None) return;
        bool moves = key.Key is "Down" or "Up" or "PageDown" or "PageUp" or "Home" or "End";
        // Overlapping folders are only reviewed, and folders that match leave nothing to review: their footers offer the
        // rows and Esc, or Esc alone, and no other key changes the plan.
        if (count == 0 || review.Overlap is not null && !moves) return;
        // Any key but Enter ends Enter's refusal, so the note never contradicts the plan below it (the twenty-third review:
        // Space included a row under "Nothing is included"); an overlap's note stays.
        if (key.Key != "Enter") review.Problem = null;
        switch (key.Key)
        {
            case "Down": review.Index++; break;
            case "Up": review.Index--; break;
            case "PageDown": review.Index += page; break;
            case "PageUp": review.Index -= page; break;
            case "Home": review.Index = 0; break;
            case "End": review.Index = count - 1; break;
            case "Space" when count > 0 && review.Items[Math.Clamp(review.Index, 0, count - 1)] is { CanInclude: true } item:
                item.Include = !item.Include;
                review.Revision++;
                break;
            case "D":
                review.SourceIsLeft = !review.SourceIsLeft;
                // A new direction removes from the other folder: permanent removal is chosen again there, never carried over.
                review.Permanent = false;
                ProposeSync(review);
                break;
            case "M":
                review.Mode = review.Mode == SyncMode.Update ? SyncMode.Mirror : SyncMode.Update;
                // Permanent removal belongs to Mirror: leaving Mirror turns it off, so Update never carries it unseen.
                if (review.Mode == SyncMode.Update) review.Permanent = false;
                ProposeSync(review);
                break;
            case "P" when review.Mode == SyncMode.Mirror: review.Permanent = !review.Permanent; review.Revision++; break;
            case "Enter" when SyncWords(review) is { Length: > 0 } words && review.Overlap is null && review.Comparison.Complete:
                review.Confirming = true;
                review.Words = words;
                review.WordIndex = 0;
                review.Problem = null;
                _field.Set("", 16);
                break;
            case "Enter": SubmitSync(review); break;
        }
        review.Index = Math.Clamp(review.Index, 0, Math.Max(0, count - 1));
    }

    /// <summary>
    /// The words this plan's approval asks for (M-44): "delete" when it removes permanently, "replace" when it replaces
    /// files through the reviewed replace, which deletes the old file (H-10).
    /// </summary>
    private static TypedWord[] SyncWords(SyncReview review) =>
        [.. PermanentRemovals(review) > 0 ? [TypedWord.Delete] : Array.Empty<TypedWord>(),
            .. ReplacedFiles(review) > 0 ? [TypedWord.Replace] : Array.Empty<TypedWord>()];

    /// <summary>The included steps that replace a target file through the reviewed replace, deleting the old one.</summary>
    private static int ReplacedFiles(SyncReview review) => review.Replaces
        ? review.Items.Count(item => item.Include && item.CanInclude && item.Action is SyncAction.Replace or SyncAction.ReplaceOlder)
        : 0;

    /// <summary>The included Mirror removals that would delete permanently, bypassing the bin.</summary>
    private static int PermanentRemovals(SyncReview review) => review.Permanent && review.Mode == SyncMode.Mirror
        ? review.Items.Count(item => item.Action == SyncAction.Remove && item.Include && item.CanInclude) : 0;

    private void SubmitSync(SyncReview review) => SubmitSync(review, targetChecked: false, review.Revision, SyncWords(review));

    /// <summary>
    /// Submits the plan approved at <paramref name="revision"/> with the typed words <paramref name="approved"/> (none when it
    /// needed none). A plan that changed since, or that would need other words, is not submitted.
    /// </summary>
    private void SubmitSync(SyncReview review, bool targetChecked, int revision, TypedWord[] approved)
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        // An overlap is refused before Enter, which its review ignores: the note gives the cause and the verdict says
        // synchronizing is not offered (Enter had repeated the cause, a line longer).
        if (review.Overlap is not null) return;
        if (!review.Comparison.Complete) { review.Problem = OperationsMsg.ComparisonDidNotFinishSoItText; return; }
        var target = review.SourceIsLeft ? review.Right : review.Left;
        // TARGET's refusal stats its path: read off the loop, and the sync is submitted when it passes, from this very review
        // (review round 3, past pages #3's list).
        if (!targetChecked && target.IsFileSystem)
        {
            // Bound to the plan approved now (its revision and words); the plan keys wait while it is pending, the page says
            // so, and Esc cancels it (review round 4, #1).
            var asNow = PageAsNow();
            int pending = review.SubmitPending = ++review.SubmitGeneration;
            WhenPathAllowed(target.Path,
                () => asNow() && ReferenceEquals(_sync, review) && review.SubmitPending == pending && review.Revision == revision,
                () => SubmitSync(review, targetChecked: true, revision, approved),
                problem: new(() => review.Problem, value => review.Problem = value),
                checkingWords: OperationsMsg.CheckingTargetsFolderText(),
                settled: () => { if (review.SubmitPending == pending) review.SubmitPending = 0; });
            return;
        }
        if (review.Revision != revision || !SyncWords(review).SequenceEqual(approved))
        {
            review.Problem = OperationsMsg.PlanChangedBeforeItSubmittedNothingText();
            return;
        }
        if (!targetChecked && LocationRefusal(target) is { } refusal) { review.Problem = refusal; return; }
        var requests = SyncPlanner.BuildRequests(review.Items, review.SourceIsLeft, target, _providers, review.Permanent)
            .Select(BindRemovalsToComparedObjects).ToList();
        if (requests.Count == 0) { review.Problem = OperationsMsg.NothingIncludedSoNothingWouldChangeText; return; }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost) return;
            try
            {
                var source = review.SourceIsLeft ? review.Left : review.Right;
                var reviewed = SyncPlanner.Describe(review.Items);
                _jobs.SubmitSyncGroup(requests, source.Path, target.Path, reviewed);
                _status = OperationsMsg.SynchronizingPlanText(reviewed);
                _sync = null;
                ClosePage(Page.SyncReview);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            { review.Problem = ErrorText.ForPeople(ex); }
        }
    }

    /// <summary>
    /// A Mirror removal carries the identity each item had when compared (its tree review's root), so the identified Trash
    /// or deletion route removes only that object; an item the comparison could not review keeps its refusal.
    /// </summary>
    private static JobRequest BindRemovalsToComparedObjects(JobRequest request)
    {
        if (!request.OnlyAsCompared || request.ExpectedSourceTrees is not { } trees) return request;
        var expected = new Dictionary<ItemRef, SourcePathReview>();
        foreach (var source in request.Sources)
            if (trees.TryGetValue(source, out var tree) &&
                tree.Tree.Items.FirstOrDefault(item => PathUtil.SafetyComparer.Equals(item.Path, tree.Tree.Root))?.Version is { Identity: not null } root)
                expected[source] = root;
        return new JobRequest
        {
            Kind = request.Kind,
            Sources = request.Sources,
            Mode = request.Mode,
            Description = request.Description,
            OnlyAsCompared = request.OnlyAsCompared,
            ResolvingNames = request.ResolvingNames,
            ExpectedContents = request.ExpectedContents,
            ExpectedSourceTrees = request.ExpectedSourceTrees,
            ExpectedSources = expected,
            Options = request.Options,
        };
    }

    private void DrawSyncReview(TerminalFrame frame)
    {
        if (_sync is not { } review) return;
        var (source, target) = review.SourceIsLeft ? (review.Left, review.Right) : (review.Right, review.Left);
        // Permanent removal is unmistakable: the title says so in the warning bar, its rows say DELETE, the verdict says the
        // removals are permanent, and Enter waits for "delete" typed (the eighteenth review: a muted "P Delete" changed it).
        bool permanent = review.Permanent && review.Mode == SyncMode.Mirror;
        LocalizedText left = OperationsMsg.SyncSideText(PanelSide.Left), right = OperationsMsg.SyncSideText(PanelSide.Right);
        var direction = review.SourceIsLeft ? Fmt.Route(left, right) : Fmt.Route(right, left);
        var mode = OperationsMsg.SyncModeWordsText(
            permanent ? review.Replaces ? SyncPlanMode.MirrorPermanent : SyncPlanMode.MirrorPermanentNoReplacements
            : review.Mode == SyncMode.Mirror ? review.Replaces ? SyncPlanMode.Mirror : SyncPlanMode.MirrorNoReplacements
            : review.Replaces ? SyncPlanMode.Update : SyncPlanMode.UpdateNoReplacements);
        frame.PutTitle(Fmt.Gap(Fmt.Gap(OperationsMsg.SynchronizeTitleText, mode), direction), permanent ? FrameTone.Warning : FrameTone.Accent);
        LocalizedText from = DisplayMsg.FromLabelText, to = DisplayMsg.ToLabelText;
        int column = ValueColumn(from, to), pathRoom = Math.Max(10, _width - 1 - column);
        PutFact(frame, 1, from, column, TerminalEvidence.Escaped(TerminalText.TailCell(TerminalText.PathEvidence(source.Path), pathRoom)));
        PutFact(frame, 2, to, column, TerminalEvidence.Escaped(TerminalText.TailCell(TerminalText.PathEvidence(target.Path), pathRoom)), FrameTone.Target);
        var bin = RecycleText.Kind;
        var comparison = review.Comparison;
        // The summary wraps rather than lose its end at 60 columns: that end says where removals go.
        TerminalLine[] summary = TerminalText.WordWrap(Fmt.Clauses(
                OperationsMsg.DifferencesInFoldersText(comparison.Entries.Count(entry => entry.IsDifference),
                    OperationsMsg.FoldersInFoldersText(comparison.FoldersVisited)),
                comparison.Complete ? null : OperationsMsg.ComparisonDidNotFinishText,
                review.Mode != SyncMode.Mirror ? null : review.Permanent ? OperationsMsg.RemovalsGoPermanentlyText : OperationsMsg.RemovalsGoToBinText(bin)),
            Math.Max(20, _width - 1), 3);
        for (int line = 0; line < summary.Length; line++)
            frame.Put(3 + line, 0, summary[line], tone: comparison.Complete && !permanent ? FrameTone.Muted : FrameTone.Warning);
        int keptTop = 3 + Math.Max(1, summary.Length);
        // The third review's N2: on a file system where FileCat does not replace files, a changed file stays stale, so the
        // review says so above the list, in full, before anything runs.
        TerminalLine[] kept = review.KeptChanged == 0 ? [] : TerminalText.WordWrap(Fmt.Sentences(
                OperationsMsg.ChangedFilesNotUpdatedText(review.KeptChanged), review.Mode == SyncMode.Mirror
                    ? OperationsMsg.OnlyNewItemsCopiedExtraRemovedText : OperationsMsg.OnlyNewItemsCopiedText),
            Math.Max(20, _width - 1), 3);
        // Where the target's replace deletes the old file (H-10), the review says so whenever a replacement is included.
        if (kept.Length == 0 && ReplacedFiles(review) is > 0 and var replaced)
            kept = TerminalText.WordWrap(OperationsMsg.FilesReplacedNotKeptText(bin, replaced), Math.Max(20, _width - 1), 3);
        for (int line = 0; line < kept.Length; line++) frame.Put(keptTop + line, 0, kept[line], tone: FrameTone.Warning);
        // Above the verdict: the focused row's reason, whole (the list cuts it even at 80 columns), or, while Enter waits for
        // "delete", what that deletes. The list gives up rows for them.
        int removals = PermanentRemovals(review), top = keptTop + kept.Length + 1;
        List<(TerminalLine Text, FrameTone Tone)> notes = [];
        // A refusal is a note while it stands, wrapped whole: the one-row verdict cut an overlap's cause (the twenty-second
        // review). Enter's refusal takes the reason's place until the next key; an overlap's cause stands above the focused
        // row's reason, which still shows each cut cell whole (the twenty-third). A refusal that needs more rows, such as
        // one naming a deep path, takes them from the list, which keeps two.
        LocalizedText? refusal = review.Confirming ? null : review.Problem ?? review.Overlap;
        bool reasons = !review.Confirming && review.Problem is null && review.Items.Count > 0;
        int refusalLines = 0;
        if (review.Confirming && review.Word == TypedWord.Delete)
        {
            int folders = review.Items.Count(item => item.Action == SyncAction.Remove && item.Include && item.CanInclude && item.Entry.IsFolder);
            notes.AddRange(TerminalText.WordWrap(Fmt.Clauses(OperationsMsg.DeletesInTargetPermanentlyText(
                    folders == 0 ? FoldersAmong.None : folders == 1 ? FoldersAmong.One : FoldersAmong.Many, removals),
                OperationsMsg.NothingGoesToBinText(bin)), Math.Max(20, _width - 1), 2).Select(line => (line, FrameTone.Warning)));
        }
        else if (review.Confirming)
            notes.AddRange(TerminalText.WordWrap(OperationsMsg.ReplacesInTargetText(ReplacedFiles(review)), Math.Max(20, _width - 1), 2)
                .Select(line => (line, FrameTone.Warning)));
        if (refusal is not null)
        {
            int room = Math.Max(3, _height - 4 - top - (reasons ? 3 : 0));
            var said = TerminalText.WordWrap(refusal.ToSegments(), Math.Max(20, _width - 1), room).ToList();
            refusalLines = said.Count;
            notes.AddRange(said.Select(line => (line, FrameTone.Warning)));
        }
        if (reasons)
        {
            var focused = review.Items[Math.Clamp(review.Index, 0, review.Items.Count - 1)];
            var path = TerminalEvidence.Escaped(TerminalText.BarePathEvidence(focused.Entry.RelativePath +
                (focused.Entry.IsFolder ? "/" : ""), TerminalText.LocalPathStyle, review.Twins.Contains(focused.Entry.RelativePath)));
            notes.AddRange(TerminalText.WordWrap(Fmt.Gap(OperationsMsg.ReasonLabelText, Fmt.LabelValue(path, focused.Reason)).ToSegments(),
                Math.Max(20, _width - 1), rows: 3).Select(line => (line, FrameTone.Muted)));
        }
        // The reason keeps three rows whatever it holds, so the list's height does not follow the focus and paging by the
        // rows drawn skips none (the twenty-first review); a refusal above it stays while the focus moves (an overlap) or
        // ends with the next key (Enter's), whose step is then the shorter list's. The notes sit at the bottom of their
        // rows, so a spare row parts a shorter note from the list (the twenty-second).
        int noteRows = notes.Count + (review.Confirming ? 1 : 0);
        int reasonTop = _height - 2 - Math.Max(Math.Max(3, noteRows), refusalLines + (reasons ? 3 : 0));
        int notesTop = _height - 2 - noteRows;
        for (int line = 0; line < notes.Count; line++) frame.Put(notesTop + line, 0, notes[line].Text, tone: notes[line].Tone);
        if (review.Confirming && review.Word is { } asked) PutField(frame, notesTop + notes.Count, TypeWordLabel(asked), FrameTone.Warning);
        int rows = Math.Max(1, reasonTop - top);
        // "Match" only when the comparison finished: an unfinished one found no difference, which is all it can say.
        if (review.Items.Count == 0)
            frame.Put(top, 0, comparison.Complete ? OperationsMsg.FoldersMatchNothingToSynchronizeText
                : OperationsMsg.NoDifferenceFoundButComparisonDidText,
                tone: comparison.Complete ? FrameTone.Success : FrameTone.Warning);
        int first = Math.Clamp(review.Index - rows / 2, 0, Math.Max(0, review.Items.Count - rows));
        // PgUp/PgDn step by the rows drawn, and a list longer than its rows says which it shows (the twentieth review: a fixed
        // step skipped rows that nothing revealed).
        review.PageRows = rows;
        if (review.Items.Count > rows)
            frame.Put(top - 1, 0, OperationsMsg.RowsShownOfListText(first + 1, Math.Min(review.Items.Count, first + rows), review.Items.Count),
                tone: FrameTone.Muted);
        int actionWidth = Enum.GetValues<SyncRowAction>().Max(word => TerminalText.Width(OperationsMsg.SyncActionWordText(word)));
        for (int i = first; i < Math.Min(review.Items.Count, first + rows); i++)
        {
            var item = review.Items[i];
            var action = item.Action switch
            {
                SyncAction.Copy => SyncRowAction.Copy, SyncAction.ReplaceOlder => SyncRowAction.Update, SyncAction.Replace => SyncRowAction.Replace,
                SyncAction.Remove => permanent ? SyncRowAction.DeletePermanently : SyncRowAction.Remove, _ => SyncRowAction.Keep,
            };
            string box = item.CanInclude && review.Overlap is null ? item.Include ? "[x]" : "[ ]" : " - ";
            string path = item.Entry.RelativePath + (item.Entry.IsFolder ? "/" : "");
            int pathWidth = Math.Max(10, _width / 2 - 14);
            bool selected = i == review.Index;
            // While the word is typed the field holds the focus: the list's row keeps its ">" but not the focus bar.
            frame.Put(top + i - first, 0, TerminalText.InRow(1, selected ? ">" : " ", box,
                TerminalText.Row(new TerminalCell(OperationsMsg.SyncActionWordText(action), actionWidth)),
                TerminalText.PadCell(TerminalText.TailCell(TerminalText.BarePathEvidence(path, TerminalText.LocalPathStyle,
                    review.Twins.Contains(item.Entry.RelativePath)), pathWidth), pathWidth), item.Reason).InList(), selected && !review.Confirming,
                tone: item.Action == SyncAction.Remove && item.Include ? FrameTone.Warning : item.Include ? FrameTone.Default : FrameTone.Muted);
        }
        var plan = Fmt.Clauses(SyncPlanner.Describe(review.Items),
            removals == 0 ? null : OperationsMsg.RemovalsArePermanentText(Count.OneOrMany(removals)));
        bool typedWrong = review.Confirming && review.Problem is not null;
        frame.Put(_height - 2, 0, review.Overlap is not null ? OperationsMsg.SynchronizeNotOfferedNoteAboveSaysText
                : typedWrong ? review.Problem! : plan,
            tone: review.Overlap is not null || typedWrong || removals > 0 ? FrameTone.Warning : FrameTone.Mark);
        // While a submit waits for TARGET's check, only Esc acts: the row says what it does (review round 5, #4).
        frame.Put(_height - 1, 0, review.SubmitPending != 0 ? OperationsMsg.EscCancelSubmitText()
            : review.Confirming
            ? FitKeys(_width, OperationsMsg.EnterSynchronizeUpDownPgUpPgDn())
            : review.Items.Count == 0 ? OperationsMsg.EscBackText()
            : review.Overlap is not null
            ? OperationsMsg.UpDownPgUpPgDnRowsEscText()
            : review.Mode == SyncMode.Mirror
            ? FitKeys(_width, OperationsMsg.EnterSynchronizeSpaceIncludeDDirection())
            : FitKeys(_width, OperationsMsg.EnterSynchronizeSpaceIncludeDDirectionM()), tone: FrameTone.Accent);
    }

    /// <summary>Tests: a refusal as Enter would leave it, such as one naming a deep path.</summary>
    internal void RefuseSyncForTests(LocalizedText problem)
    {
        if (_sync is { } review) review.Problem = problem;
    }

    private void DisposeSync()
    {
        CancelWork(_treeCompareStop);
        _treeCompareStop = null;
        _sync = null;
    }
}
