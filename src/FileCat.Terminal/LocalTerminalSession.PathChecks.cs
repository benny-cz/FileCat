using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Recovery;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

/// <summary>
/// File-system checks that a key's action waits for, read on the path's own check lane, never on the terminal loop (review
/// round 2, #3). A path refusal stats every folder on the path, and a mount that stopped answering would otherwise freeze
/// the whole terminal. The loop goes on at once; the action goes on, on the loop, when the answer comes.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    /// <summary>The latest check: an answer to an earlier one is dropped, as its key was superseded.</summary>
    private int _pathCheck;

    /// <summary>How long a check may take before its action is dropped as not answering.</summary>
    internal TimeSpan PathCheckDeadline { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The lane the terminal's own checks of <paramref name="path"/> run on (review round 3, M4): one per mount point on
    /// Linux and macOS, found from the mount table without touching the path, one per volume on Windows. It is apart from
    /// the lane of the mount's listings, so a check that hangs uses up neither them nor another mount's checks.
    /// </summary>
    [return: Technical]
    internal static string CheckLane(string path) => "check:" + LaneMount(path);

    /// <summary>
    /// The mount point (or volume) that holds <paramref name="path"/>, by name only: its device key, which is per mount on
    /// Linux and macOS since 1.1.0 (docs/design/FILECAT_PER_MOUNT_QUEUES.md).
    /// </summary>
    private static string LaneMount(string path) => PathUtil.GetDeviceKey(path);

    /// <summary>
    /// Why a check gave no answer: as evidence that names the path, and in FileCat's plain words, without a path, for a
    /// page's own problem line, which is escaped once as it shows (review round 4, #9).
    /// </summary>
    private sealed record LaneProblem(LocalizedText Shown, LocalizedText Words);

    /// <summary>A page's own problem line, where a pending check and its outcome show (review round 4, #9).</summary>
    private sealed record ProblemLine(Func<LocalizedText?> Get, Action<LocalizedText?> Set);

    /// <summary>
    /// A check lane: whether a check runs there, the path of one past its deadline that still holds it, and the checks asked
    /// for meanwhile, in order, each with a deadline counted from when it was asked (review round 4, #2).
    /// </summary>
    private sealed class CheckLaneState
    {
        internal bool Running;
        internal string? HungPath;
        internal readonly LinkedList<QueuedCheck> Waiting = new();
        /// <summary>Which start holds the lane: a late "free" from an earlier check frees nothing.</summary>
        internal int Token;
    }

    /// <summary>
    /// A check waiting for its lane: it starts when the lane frees, or hears that it did not answer when its deadline passes
    /// first, or that the lane is not answering when the check before it hangs.
    /// </summary>
    private sealed class QueuedCheck(Action start, Action<LaneProblem> refuse, Func<bool>? wanted)
    {
        internal Action Start { get; } = start;
        internal Action<LaneProblem> Refuse { get; } = refuse;
        /// <summary>Whether its answer can still act: a check a later key superseded is answered, never run.</summary>
        internal bool Wanted => wanted?.Invoke() != false;
        internal CancellationTokenRegistration Expiry;
    }

    /// <summary>The answer of a waiting check a later key superseded: it never ran, and its key does nothing.</summary>
    private static LaneProblem Superseded
    {
        get
        {
            var words = SessionMsg.LaterKeyReplacedThisCheckNothingText;
            return new(words, words);
        }
    }

    /// <summary>
    /// How long a key waits for its check before the loop goes on: a local disk answers well within it, so the key acts at
    /// once as it did; a slow or stopped mount holds the loop no longer, and its answer comes later (review round 3).
    /// </summary>
    internal TimeSpan InlineCheckWait { get; set; } = TimeSpan.FromMilliseconds(200);

    /// <summary>Runs as a check starts on its lane, for tests that hold it while a key arrives.</summary>
    internal Action? HoldPathChecksForTests { get; set; }

    private readonly Dictionary<string, CheckLaneState> _checkLanes = new(StringComparer.Ordinal);

    private static LaneProblem DidNotAnswer(string path) => new(
        SessionMsg.PathDidNotAnswerText(TerminalEvidence.Path(path)), SessionMsg.FolderDidNotAnswerText);

    /// <summary>A lane held by a check past its deadline: the refusal names the path that hung, not the healthy one asked
    /// about (review round 4, #4).</summary>
    private static LaneProblem StillNotAnswering(string hungPath) => new(
        SessionMsg.CheckStillNotAnsweringText(TerminalEvidence.Path(hungPath)), SessionMsg.DiskCheckStillNotAnsweringText);

    /// <summary>
    /// Runs <paramref name="check"/> on <paramref name="path"/>'s check lane, one check at a time per lane (review round 3,
    /// M4). Checks asked for while another runs there wait in order, each with its deadline counted from when it was asked;
    /// while one that passed its deadline still holds the lane, none starts, and every check there, waiting or new, hears at
    /// once that the lane is still not answering (review round 4, #2). <paramref name="answered"/> runs on the loop with the
    /// answer, or with a problem and no answer.
    /// </summary>
    private void RunLaneCheck<T>(string path, Func<T> check, Action<T, LaneProblem?> answered, Func<bool>? wanted = null)
    {
        string lane = CheckLane(path);
        if (!_checkLanes.TryGetValue(lane, out var state)) _checkLanes[lane] = state = new CheckLaneState();
        if (state.HungPath is { } hung) { answered(default!, StillNotAnswering(hung)); return; }
        var deadline = new CancellationTokenSource(PathCheckDeadline);
        if (!state.Running) { StartLaneCheck(state, lane, path, check, answered, deadline, inline: true); return; }
        // A key repeated on a slow lane asks again and again: the checks it superseded are answered now and never run, so
        // the latest neither waits behind them nor expires there (review round 5, #2).
        DropUnwanted(state);
        var queued = new QueuedCheck(() => StartLaneCheck(state, lane, path, check, answered, deadline, inline: false),
            problem => { deadline.Dispose(); answered(default!, problem); }, wanted);
        var node = state.Waiting.AddLast(queued);
        // Past its deadline before the lane frees, it is answered then and never starts.
        queued.Expiry = deadline.Token.Register(() => _owner.TryPost(() =>
        {
            if (node.List is null) return;
            state.Waiting.Remove(node);
            if (!_disposed) queued.Refuse(DidNotAnswer(path));
        }));
    }

    /// <summary>Answers the waiting checks that a later key superseded, without running them.</summary>
    private void DropUnwanted(CheckLaneState state)
    {
        for (var node = state.Waiting.First; node is not null;)
        {
            var next = node.Next;
            if (!node.Value.Wanted)
            {
                state.Waiting.Remove(node);
                node.Value.Expiry.Dispose();
                if (!_disposed) node.Value.Refuse(Superseded);
            }
            node = next;
        }
    }

    /// <summary>
    /// Starts a check on its lane. <paramref name="inline"/>: the key that asked waits up to
    /// <see cref="InlineCheckWait"/> for it. A check the lane frees for starts without that wait: its key is long past, and
    /// its answer comes as any late one does (review round 5, #2).
    /// </summary>
    private void StartLaneCheck<T>(CheckLaneState state, string lane, string path, Func<T> check, Action<T, LaneProblem?> answered,
        CancellationTokenSource deadline, bool inline)
    {
        state.Running = true;
        int token = ++state.Token;
        int started = 0, finished = 0;
        var hold = HoldPathChecksForTests;
        var task = _io.Run(lane, IoPriority.Interactive, _ =>
        {
            Volatile.Write(ref started, 1);
            try
            {
                hold?.Invoke();
                return check();
            }
            // The lane is free again only when the call returns, even long after its deadline.
            finally
            {
                Volatile.Write(ref finished, 1);
                _owner.TryPost(() => LaneFree(lane, token));
            }
        }, deadline.Token);
        // Most checks answer at once: the key acts now, as when it read them on the loop.
        if (inline)
        {
            try { task.Wait(InlineCheckWait); }
            catch (AggregateException) { }
        }
        if (inline && task.IsCompletedSuccessfully)
        {
            deadline.Dispose();
            LaneFree(lane, token);
            answered(task.Result, null);
            return;
        }
        _ = FinishAsync();

        async Task FinishAsync()
        {
            T answer = default!;
            LaneProblem? problem = null;
            try { answer = await task.ConfigureAwait(false); }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                problem = DidNotAnswer(path);
                // Abandoned while it runs, it still holds a worker: the lane is hung until it returns. Never started, the
                // lane is free.
                bool holding = Volatile.Read(ref started) == 1 && Volatile.Read(ref finished) == 0;
                _owner.TryPost(() =>
                {
                    if (holding) LaneHung(lane, token, path);
                    else if (Volatile.Read(ref started) == 0) LaneFree(lane, token);
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var reason = ErrorText.ForPeople(ex);
                problem = new(SessionMsg.PathNotCheckedText(TerminalEvidence.Path(path), TerminalText.Evidence(reason)),
                    SessionMsg.FolderNotCheckedText(reason));
            }
            finally { deadline.Dispose(); }
            _owner.TryPost(() => { if (!_disposed) answered(answer, problem); });
        }
    }

    private void LaneHung(string lane, int token, string path)
    {
        if (!_checkLanes.TryGetValue(lane, out var state) || !state.Running || state.Token != token) return;
        state.HungPath = path;
        // The checks waiting there hear it now, not when the hung call returns, which on a hard mount may be hours away.
        while (state.Waiting.First is { } node)
        {
            state.Waiting.RemoveFirst();
            node.Value.Expiry.Dispose();
            if (!_disposed) node.Value.Refuse(StillNotAnswering(path));
        }
    }

    private void LaneFree(string lane, int token)
    {
        if (!_checkLanes.TryGetValue(lane, out var state) || state.Token != token || !state.Running) return;
        state.Running = false;
        state.HungPath = null;
        if (_disposed) return;
        DropUnwanted(state);
        if (state.Waiting.First is not { } node) return;
        state.Waiting.RemoveFirst();
        node.Value.Expiry.Dispose();
        node.Value.Start();
    }

    /// <summary>
    /// Runs <paramref name="check"/> on the check lane of <paramref name="path"/>, then <paramref name="then"/> on the loop
    /// with its answer, unless the session ended, a later check began, or <paramref name="current"/> says what the key
    /// acted on is gone: then <paramref name="dropped"/> runs instead. A check past its deadline is abandoned (its worker
    /// stays with the call until it returns, and the lane counts as hung) and <paramref name="late"/>, or the status, says
    /// the path did not answer. Returns the check's generation.
    /// </summary>
    private int CheckOffLoop<T>(string path, Func<T> check, Func<bool> current, Action<T> then, Action<LaneProblem>? late = null,
        Action? dropped = null)
    {
        int generation = ++_pathCheck;
        RunLaneCheck(path, check, wanted: () => generation == _pathCheck, answered: (answer, problem) =>
        {
            if (_disposed) return;
            // Superseded, or what the key acted on changed: dropped, so its pending "Checking" goes too (review round 4).
            if (generation != _pathCheck || !current()) { dropped?.Invoke(); Changed?.Invoke(); return; }
            if (problem is null) then(answer);
            else if (late is not null) late(problem);
            else _status = problem.Shown;
            Changed?.Invoke();
        });
        return generation;
    }

    /// <summary>
    /// What the panels show as a key begins an action: the same active panel and tab, on the panels, and in both panels the
    /// same listing, folder, focused item and marks (their revision: the same count of other marks is another selection).
    /// An action whose check answers after any of them changed is dropped, so it never acts on what the key did not see
    /// (review round 4, the general rule).
    /// </summary>
    private Func<bool> PanelAsNow()
    {
        int panel = _active;
        var active = Active;
        var target = Target;
        var location = active.Location;
        var targetLocation = target.Location;
        string? focused = FocusedName(active), targetFocused = FocusedName(target);
        var marks = active.MarkRevision;
        var targetMarks = target.MarkRevision;
        return () => _active == panel && VisiblePage == Page.Panels && ReferenceEquals(Active, active) &&
            ReferenceEquals(Target, target) && Equals(active.Location, location) && Equals(target.Location, targetLocation) &&
            FocusedName(active) == focused && FocusedName(target) == targetFocused &&
            active.MarkRevision == marks && target.MarkRevision == targetMarks;

        static string? FocusedName(ListingModel listing) => listing.TryGetFocused(out var entry) ? entry.Name : null;
    }

    /// <summary>
    /// A panel key's action that needs its path allowed (a local drive, no link on the way): "Checking" shows while the
    /// refusal is read off the loop, and the action runs when it is allowed and the panel still shows what it showed.
    /// A refusal shows <paramref name="refused"/>, or the refusal's own words.
    /// </summary>
    private void WhenPanelPathAllowed(string path, Action action, LocalizedText? refused = null, Func<LocalizedText?>? also = null) =>
        WhenPathAllowed(path, PanelAsNow(), action, refused, also);

    /// <summary>
    /// What the page in front shows as a key begins an action, for keys outside the panels: the same entry and page, and
    /// the same TARGET folder.
    /// </summary>
    private Func<bool> PageAsNow()
    {
        var entry = _entries[^1];
        var page = entry.Page;
        var target = Target.Location;
        return () => ReferenceEquals(_entries[^1], entry) && entry.Page == page && Equals(Target.Location, target);
    }

    /// <summary>
    /// An action that needs <paramref name="path"/> allowed (a local drive, no link on the way) and what
    /// <paramref name="also"/> checks (a file's or folder's kind): "Checking" shows while they are read off the loop, and
    /// the action runs when they pass and <paramref name="current"/> still holds. A refusal shows <paramref name="refused"/>,
    /// or its own words naming the link, as evidence (review round 3, L12 and pages #10); <paramref name="also"/>'s problem
    /// shows as its plain words. A page with its own problem line shows all of it there instead, through
    /// <paramref name="problem"/>: <paramref name="checkingWords"/> while the check runs, then a refusal's raw words, or why
    /// it gave no answer (review round 4, #9). <paramref name="settled"/> runs as the check ends, however it ends. An action
    /// whose <paramref name="current"/> no longer holds is dropped and says so.
    /// </summary>
    private void WhenPathAllowed(string path, Func<bool> current, Action action, LocalizedText? refused = null, Func<LocalizedText?>? also = null,
        ProblemLine? problem = null, LocalizedText? checkingWords = null, Action? settled = null)
    {
        var paths = _paths;
        bool raw = problem is not null;
        // A page with its own problem line shows the pending check there, in words without a path (review round 4, #9).
        var checking = raw ? checkingWords ?? SessionMsg.CheckingFolderText : SessionMsg.CheckingPathText(TerminalEvidence.Path(path));
        int generation = _pathCheck + 1;
        _checkingShownBy = generation;
        // True while CheckOffLoop below runs: an answer then came inline, as the key's own; after it, the answer is late.
        bool answeredInline = true;
        if (raw) problem!.Set(checking);
        else _status = checking;
        // Whether this check's "Checking" still shows; it goes as the check ends, however it ends.
        bool Settle()
        {
            settled?.Invoke();
            // The status line is shared, so only this check's own "Checking" there is cleared; a page's own line has no
            // other owner, so its text decides (review round 5, #7).
            if (raw ? problem!.Get() != checking : _checkingShownBy != generation || _status != checking) return false;
            if (raw) problem!.Set(null);
            else _status = null;
            return true;
        }
        void Show(LocalizedText words, LocalizedText shown)
        {
            if (raw) problem!.Set(words);
            else _status = shown;
        }
        CheckOffLoop(path, () => (raw ? paths.Refusal(path) : paths.RefusalShown(path)) is { } refusal
                ? (refusal, (LocalizedText?)null) : ((LocalizedText?)null, also?.Invoke()),
            current, answer =>
            {
                Settle();
                if (answer.Item1 is { } refusal)
                {
                    if (raw) problem!.Set(refused ?? refusal);
                    else _status = refused ?? refusal;
                    return;
                }
                if (answer.Item2 is { } other) { if (raw) problem!.Set(other); else _status = other; return; }
                var entry = _entries[^1];
                var page = entry.Page;
                action();
                // A page its late answer opened asks first: its submitting key, pressed while "Checking" showed, went to the
                // page beneath, and the key's next repeat would submit unasked (review round 4, #6; C-01).
                if (!answeredInline && (!ReferenceEquals(_entries[^1], entry) || _entries[^1].Page != page)) AskFirst(_entries[^1]);
            },
            late: lateProblem => { Settle(); Show(lateProblem.Words, lateProblem.Shown); },
            dropped: () =>
            {
                // What the key acted on changed meanwhile, or another page covered it as the answer landed: it does nothing,
                // and says which where its "Checking" showed (review round 5, #5). A check superseded by a later one says
                // nothing; the later one's "Checking" shows.
                if (Settle() && generation == _pathCheck) { var why = DroppedWords(); Show(why, why); }
            });
        answeredInline = false;
    }

    /// <summary>
    /// <paramref name="action"/> once <paramref name="location"/> may be opened: the path of a local folder, an archive's
    /// file or a disk image is checked off the loop as any other check (review round 4, #7); a location with no local path is decided at
    /// once.
    /// </summary>
    private void WhenLocationAllowed(Location location, Func<bool> current, Action action, LocalizedText? refused = null,
        Func<LocalizedText?>? also = null, ProblemLine? problem = null)
    {
        bool local = location.IsFileSystem || InArchiveLocation(location) || location.Scheme == Schemes.Recovery &&
            !RecoveryProvider.IsDevice(location) && location.Container is { IsFileSystem: true };
        if (local && OuterPath(location) is { } outer) { WhenPathAllowed(outer, current, action, refused, also, problem); return; }
        if ((problem is null ? LocationRefusalShown(location) : LocationRefusal(location)) is { } refusal)
        {
            if (problem is not null) problem.Set(refused ?? refusal);
            else _status = refused ?? refusal;
            return;
        }
        if (also?.Invoke() is { } other) { if (problem is not null) problem.Set(other); else _status = other; return; }
        action();
    }

    /// <summary>What a dropped action says (review round 4, the general rule).</summary>
    private static LocalizedText Dropped => SessionMsg.DroppedText;

    /// <summary>
    /// Why an action was dropped: another page in front as its answer landed (Help, Operations, Quit) is named, since
    /// nothing the key acted on changed (review round 5, #5); otherwise <see cref="Dropped"/>.
    /// </summary>
    private LocalizedText DroppedWords() => IsOverlay(_entries[^1].Page)
        ? SessionMsg.DroppedUnderPageText(CoveringPageOf(_entries[^1].Page)) : Dropped;

    private static CoveringPage CoveringPageOf(Page page) => page switch
    {
        Page.Help => CoveringPage.Help,
        Page.Quit => CoveringPage.Quit,
        Page.Operations => CoveringPage.Operations,
        Page.Actions => CoveringPage.ActionsMenu,
        Page.Hotlist => CoveringPage.Hotlist,
        Page.ThemePicker => CoveringPage.ThemePicker,
        Page.Language => CoveringPage.Language,
        Page.KeyCapture => CoveringPage.KeyCapture,
        Page.FullNames => CoveringPage.FullNames,
        Page.RemotePrompt => CoveringPage.ServerQuestion,
        _ => CoveringPage.Other,
    };

    /// <summary>The check whose "Checking" shows now: an earlier check's end never clears a later one's.</summary>
    private int _checkingShownBy;
}
