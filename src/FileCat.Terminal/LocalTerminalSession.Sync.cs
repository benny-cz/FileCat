using FileCat.Core.Commands;
using FileCat.Core.Compare;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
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
    private sealed class SyncReview(TreeCompareResult comparison, Location left, Location right, string? overlap)
    {
        internal TreeCompareResult Comparison { get; } = comparison;
        internal Location Left { get; } = left;
        internal Location Right { get; } = right;
        internal string? Overlap { get; } = overlap;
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
        internal string[] Words = [];
        internal int WordIndex;

        internal string Word => Words.Length == 0 ? "" : Words[Math.Clamp(WordIndex, 0, Words.Length - 1)];
        /// <summary>The list rows the last frame drew: PgUp/PgDn step by them.</summary>
        internal int PageRows = 1;
        internal List<SyncItem> Items = [];
        internal int Index;
        internal string? Problem;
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
            string? overlap = null, error = null;
            try
            {
                string? leftFinal = files.GetFinalPath(left.Path), rightFinal = files.GetFinalPath(right.Path);
                overlap = string.IsNullOrWhiteSpace(leftFinal) || string.IsNullOrWhiteSpace(rightFinal)
                    ? "The final paths of both folders could not be verified; their overlap is unknown."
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { error = ex.Message; }
            _owner.Post(() => FinishTreeCompare(stop, result, left, right, overlap, error));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void FinishTreeCompare(CancellationTokenSource stop, TreeCompareResult? result, Location left, Location right, string? overlap,
        string? error)
    {
        if (_disposed || _treeCompareStop != stop) return;
        // The result, or why there is none, is drawn now: nothing else would wake the screen (the third review's N1).
        try { FinishTreeCompareCore(stop, result, left, right, overlap, error); }
        finally { Changed?.Invoke(); }
    }

    private void FinishTreeCompareCore(CancellationTokenSource stop, TreeCompareResult? result, Location left, Location right,
        string? overlap, string? error)
    {
        _treeCompareStop = null;
        if (error is not null) { CloseCompareForm(); _status = "Compare failed: " + error; return; }
        if (result is null) { CloseCompareForm(); _status = "Compare stopped; nothing was planned."; return; }
        // The Sync review takes the Comparing page's place wherever it is on the stack (C-01, H-07): while Help, Quit or
        // Operations covers it, what is shown stays, and the review is waiting when they close.
        bool shown = VisiblePage == Page.Comparing;
        if (!Become(Page.Comparing, Page.SyncReview))
        { _status = "Compare finished after its page was closed; nothing was planned."; return; }
        var review = _sync = new SyncReview(result, left, right, overlap);
        ProposeSync(review);
        // The compare started with Enter, the Sync review's own submitting key, so its Enter asks first (C-01).
        AskFirst(Page.SyncReview);
        if (!shown) _status = "Compare finished: review the synchronization plan.";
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
                review.Problem = "Nothing was submitted; the plan is as it was.";
            }
            return;
        }
        if (review.Confirming)
        {
            if (key == new KeyChord("Escape", KeyMods.None)) { review.Confirming = false; review.Problem = null; _field.Set("", 16); return; }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                if (!Typed(FieldText, review.Word))
                {
                    review.Problem = TypeWordRefusal(review.Word, review.Word == "replace"
                        ? "replace the target's files, whose old bytes are deleted" : "approve permanent removal");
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
    private static string[] SyncWords(SyncReview review) =>
        [.. PermanentRemovals(review) > 0 ? ["delete"] : Array.Empty<string>(),
            .. ReplacedFiles(review) > 0 ? ["replace"] : Array.Empty<string>()];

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
    private void SubmitSync(SyncReview review, bool targetChecked, int revision, string[] approved)
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        // An overlap is refused before Enter, which its review ignores: the note gives the cause and the verdict says
        // synchronizing is not offered (Enter had repeated the cause, a line longer).
        if (review.Overlap is not null) return;
        if (!review.Comparison.Complete) { review.Problem = "The comparison did not finish, so it cannot be synchronized; compare again."; return; }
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
                checkingWords: "Checking TARGET's folder" + TerminalGlyphs.Ellipsis + " Esc cancels the submit.",
                settled: () => { if (review.SubmitPending == pending) review.SubmitPending = 0; });
            return;
        }
        if (review.Revision != revision || !SyncWords(review).SequenceEqual(approved))
        {
            review.Problem = "The plan changed before it was submitted; nothing was submitted. Review it and press Enter again.";
            return;
        }
        if (!targetChecked && LocationRefusal(target) is { } refusal) { review.Problem = refusal; return; }
        var requests = SyncPlanner.BuildRequests(review.Items, review.SourceIsLeft, target, _providers, review.Permanent)
            .Select(BindRemovalsToComparedObjects).ToList();
        if (requests.Count == 0) { review.Problem = "Nothing is included, so nothing would change."; return; }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost) return;
            try
            {
                var source = review.SourceIsLeft ? review.Left : review.Right;
                var group = _jobs.SubmitSyncGroup(requests, source.Path, target.Path, SyncPlanner.Describe(review.Items));
                _status = $"Synchronizing: {group.ReviewedPlan}. F12 shows the steps; C there cancels a step.";
                _sync = null;
                ClosePage(Page.SyncReview);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            { review.Problem = ex.Message; }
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
        string mode = review.Mode.ToString().ToUpperInvariant() + (permanent ? " PERMANENT" : "");
        string direction = review.SourceIsLeft ? $"left {TerminalText.Arrow} right" : $"right {TerminalText.Arrow} left";
        frame.Put(0, 0, FitKeys(_width, $"=^.^=  SYNCHRONIZE  {mode}{(review.Replaces ? "" : " (no replacements)")}  {direction}",
            $"=^.^=  SYNCHRONIZE  {mode}  {direction}"), true, tone: permanent ? FrameTone.Warning : FrameTone.Accent);
        frame.Put(1, 0, "From  " + TerminalText.TailCell(TerminalText.PathEvidence(source.Path), Math.Max(10, _width - 7)));
        frame.Put(2, 0, "To    " + TerminalText.TailCell(TerminalText.PathEvidence(target.Path), Math.Max(10, _width - 7)), tone: FrameTone.Target);
        var comparison = review.Comparison;
        // The summary wraps rather than lose its end at 60 columns: that end says where removals go.
        string[] summary = TerminalText.WordWrap(
            $"{Many(comparison.Entries.Count(entry => entry.IsDifference), "difference")} in {Many(comparison.FoldersVisited, "folder")}" +
            (comparison.Complete ? "" : "; the comparison did not finish") + (review.Mode == SyncMode.Mirror
                ? $"; removals go {(review.Permanent ? "away PERMANENTLY" : "to " + TerminalText.TheBin)}" : ""),
            Math.Max(20, _width - 1)).Take(3).ToArray();
        for (int line = 0; line < summary.Length; line++)
            frame.Put(3 + line, 0, summary[line], tone: comparison.Complete && !permanent ? FrameTone.Muted : FrameTone.Warning);
        int keptTop = 3 + Math.Max(1, summary.Length);
        // The third review's N2: on a file system where FileCat does not replace files, a changed file stays stale, so the
        // review says so above the list, in full, before anything runs.
        string[] kept = review.KeptChanged == 0 ? [] : TerminalText.WordWrap(
            $"{UiCount(review.KeptChanged)} changed file{(review.KeptChanged == 1 ? " is" : "s are")} NOT updated: FileCat replaces files " +
            "only on a local Windows drive. Only new items are copied" + (review.Mode == SyncMode.Mirror ? " and extra ones removed." : "."),
            Math.Max(20, _width - 1)).Take(3).ToArray();
        // Where the target's replace deletes the old file (H-10), the review says so whenever a replacement is included.
        if (kept.Length == 0 && ReplacedFiles(review) is > 0 and var replaced)
            kept = TerminalText.WordWrap($"{Many(replaced, "file")} replaced: the old file is deleted once the new one is in place, " +
                "not kept in " + TerminalText.TheBin + "; Undo cannot restore its bytes.", Math.Max(20, _width - 1)).Take(3).ToArray();
        for (int line = 0; line < kept.Length; line++) frame.Put(keptTop + line, 0, kept[line], tone: FrameTone.Warning);
        // Above the verdict: the focused row's reason, whole (the list cuts it even at 80 columns), or, while Enter waits for
        // "delete", what that deletes. The list gives up rows for them.
        int removals = PermanentRemovals(review), top = keptTop + kept.Length + 1;
        List<(string Text, FrameTone Tone)> notes = [];
        // A refusal is a note while it stands, wrapped whole: the one-row verdict cut an overlap's cause (the twenty-second
        // review). Enter's refusal takes the reason's place until the next key; an overlap's cause stands above the focused
        // row's reason, which still shows each cut cell whole (the twenty-third). A refusal that needs more rows, such as
        // one naming a deep path, takes them from the list, which keeps two.
        string? refusal = review.Confirming ? null : review.Problem ?? review.Overlap;
        bool reasons = !review.Confirming && review.Problem is null && review.Items.Count > 0;
        int refusalLines = 0;
        if (review.Confirming && review.Word == "delete")
        {
            int folders = review.Items.Count(item => item.Action == SyncAction.Remove && item.Include && item.CanInclude && item.Entry.IsFolder);
            notes.AddRange(TerminalText.WordWrap($"Deletes {Many(removals, "item")} in the target PERMANENTLY" +
                (folders == 0 ? "" : folders == 1 ? ", the folder with all it holds" : ", folders with all they hold") +
                "; nothing goes to " + TerminalText.TheBin + ".", Math.Max(20, _width - 1)).Take(2).Select(line => (line, FrameTone.Warning)));
        }
        else if (review.Confirming)
            notes.AddRange(TerminalText.WordWrap($"Replaces {Many(ReplacedFiles(review), "file")} in the target; each old file is " +
                "deleted, and Undo cannot restore its bytes.", Math.Max(20, _width - 1)).Take(2).Select(line => (line, FrameTone.Warning)));
        if (refusal is not null)
        {
            int room = Math.Max(3, _height - 4 - top - (reasons ? 3 : 0));
            var said = TerminalText.WordWrap(TerminalText.Evidence(refusal), Math.Max(20, _width - 1)).ToList();
            if (said.Count > room) said = [.. said.Take(room - 1), string.Join(" ", said.Skip(room - 1))];
            refusalLines = said.Count;
            notes.AddRange(said.Select(line => (line, FrameTone.Warning)));
        }
        if (reasons)
        {
            var focused = review.Items[Math.Clamp(review.Index, 0, review.Items.Count - 1)];
            var why = TerminalText.WordWrap("Reason  " + TerminalText.BarePathEvidence(focused.Entry.RelativePath +
                (focused.Entry.IsFolder ? "/" : ""), TerminalText.LocalPathStyle, review.Twins.Contains(focused.Entry.RelativePath)) +
                ": " + TerminalText.Evidence(focused.Reason), Math.Max(20, _width - 1)).ToList();
            if (why.Count > 3) why = [why[0], why[1], string.Join(" ", why.Skip(2))];
            notes.AddRange(why.Select(line => (line, FrameTone.Muted)));
        }
        // The reason keeps three rows whatever it holds, so the list's height does not follow the focus and paging by the
        // rows drawn skips none (the twenty-first review); a refusal above it stays while the focus moves (an overlap) or
        // ends with the next key (Enter's), whose step is then the shorter list's. The notes sit at the bottom of their
        // rows, so a spare row parts a shorter note from the list (the twenty-second).
        int noteRows = notes.Count + (review.Confirming ? 1 : 0);
        int reasonTop = _height - 2 - Math.Max(Math.Max(3, noteRows), refusalLines + (reasons ? 3 : 0));
        int notesTop = _height - 2 - noteRows;
        for (int line = 0; line < notes.Count; line++) frame.Put(notesTop + line, 0, notes[line].Text, tone: notes[line].Tone);
        if (review.Confirming) PutField(frame, notesTop + notes.Count, TypeWordLabel(review.Word), FrameTone.Warning);
        int rows = Math.Max(1, reasonTop - top);
        // "Match" only when the comparison finished: an unfinished one found no difference, which is all it can say.
        if (review.Items.Count == 0)
            frame.Put(top, 0, comparison.Complete ? "The folders match: nothing to synchronize."
                : "No difference was found, but the comparison did not finish.",
                tone: comparison.Complete ? FrameTone.Success : FrameTone.Warning);
        int first = Math.Clamp(review.Index - rows / 2, 0, Math.Max(0, review.Items.Count - rows));
        // PgUp/PgDn step by the rows drawn, and a list longer than its rows says which it shows (the twentieth review: a fixed
        // step skipped rows that nothing revealed).
        review.PageRows = rows;
        if (review.Items.Count > rows)
            frame.Put(top - 1, 0, $"Rows {UiCount(first + 1)}-{UiCount(Math.Min(review.Items.Count, first + rows))}/{UiCount(review.Items.Count)}",
                tone: FrameTone.Muted);
        for (int i = first; i < Math.Min(review.Items.Count, first + rows); i++)
        {
            var item = review.Items[i];
            string action = item.Action switch
            {
                SyncAction.Copy => "copy   ", SyncAction.ReplaceOlder => "update ", SyncAction.Replace => "replace",
                SyncAction.Remove => permanent ? "DELETE " : "REMOVE ", _ => "keep   ",
            };
            string box = item.CanInclude && review.Overlap is null ? item.Include ? "[x]" : "[ ]" : " - ";
            string path = item.Entry.RelativePath + (item.Entry.IsFolder ? "/" : "");
            int pathWidth = Math.Max(10, _width / 2 - 14);
            bool selected = i == review.Index;
            // While the word is typed the field holds the focus: the list's row keeps its ">" but not the focus bar.
            frame.Put(top + i - first, 0, $"{(selected ? ">" : " ")} {box} {action} " +
                TerminalText.PadCell(TerminalText.TailCell(TerminalText.BarePathEvidence(path, TerminalText.LocalPathStyle,
                    review.Twins.Contains(item.Entry.RelativePath)), pathWidth), pathWidth) + " " +
                TerminalText.Evidence(item.Reason), selected && !review.Confirming,
                tone: item.Action == SyncAction.Remove && item.Include ? FrameTone.Warning : item.Include ? FrameTone.Default : FrameTone.Muted);
        }
        string plan = SyncPlanner.Describe(review.Items) +
            (removals == 0 ? "" : removals == 1 ? "; the removal is PERMANENT" : "; the removals are PERMANENT");
        bool typedWrong = review.Confirming && review.Problem is not null;
        string verdict = review.Overlap is not null ? "Synchronize is not offered; the note above says why."
            : typedWrong ? review.Problem! : plan;
        frame.Put(_height - 2, 0, TerminalText.Evidence(verdict),
            tone: review.Overlap is not null || typedWrong || removals > 0 ? FrameTone.Warning : FrameTone.Mark);
        // While a submit waits for TARGET's check, only Esc acts: the row says what it does (review round 5, #4).
        frame.Put(_height - 1, 0, review.SubmitPending != 0 ? "Esc Cancel the submit"
            : review.Confirming
            ? FitKeys(_width, "Enter Synchronize  Up/Down PgUp/PgDn Rows  Ctrl+U Clear  Esc Back to review",
                "Enter Sync  Up/Down PgUp/PgDn Rows  Esc Back to review")
            : review.Items.Count == 0 ? "Esc Back"
            : review.Overlap is not null
            ? "Up/Down PgUp/PgDn Rows  Esc Back"
            : review.Mode == SyncMode.Mirror
            ? FitKeys(_width, "Enter Synchronize  Space Include  D Direction  M Mode  P Permanent  Esc Back",
                "Enter Sync  Space Incl  D Dir  M Mode  P Permanent  Esc Back")
            : FitKeys(_width, "Enter Synchronize  Space Include  D Direction  M Mode  Esc Back",
                "Enter Sync  Space Incl  D Dir  M Mode  Esc Back"), tone: FrameTone.Accent);
    }

    /// <summary>Tests: a refusal as Enter would leave it, such as one naming a deep path.</summary>
    internal void RefuseSyncForTests(string problem)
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
