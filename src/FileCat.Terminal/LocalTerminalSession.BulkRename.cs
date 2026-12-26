using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Operations;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Bulk rename (M; the shared Ctrl+M arrives as Enter in a terminal): rules with name and extension masks ([N], [E], [C],
/// [P], [YMD], [hms], [N2-5]…), search and replace, case and counter. The full old → new preview is computed off the
/// terminal loop with on-disk collision checks. Enter captures each changed item's identity and submits the shared Rename
/// job. That job sets every item aside under a FileCat temporary name and renames only the object it reviewed; Ctrl+Z
/// reviews an Undo.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private const int MaxBulkRename = 10_000;
    private static LocalizedText[] RenameFieldLabels =>
    [
        OperationsMsg.NameMaskFieldText, OperationsMsg.ExtensionFieldText, OperationsMsg.SearchFieldText, OperationsMsg.ReplaceFieldText,
        OperationsMsg.RegularExpressionFieldText, OperationsMsg.MatchCaseFieldText, OperationsMsg.CaseFieldText,
        OperationsMsg.CounterStartFieldText, OperationsMsg.CounterDigitsFieldText,
    ];
    private static readonly RenameCase[] RenameCases =
        [RenameCase.Unchanged, RenameCase.Lower, RenameCase.Upper, RenameCase.FirstUpper, RenameCase.Title];

    /// <summary>A case choice in words, not its enum name ("FirstUpper"), each written as it changes names (L-65).</summary>
    internal static LocalizedText CaseLabel(RenameCase value) => value switch
    {
        RenameCase.Unchanged => OperationsMsg.AsTypedText,
        RenameCase.Lower => OperationsMsg.LowerCaseText,
        RenameCase.Upper => OperationsMsg.UpperCaseText,
        RenameCase.FirstUpper => OperationsMsg.FirstLetterUpperText,
        RenameCase.Title => OperationsMsg.TitleCaseText,
        _ => TerminalText.Code(value.ToString()),
    };

    private sealed class RenameForm(IReadOnlyList<ItemRef> items, Location location, ListingModel listing, long markRevision)
    {
        internal IReadOnlyList<ItemRef> Items { get; } = items;
        internal Location Location { get; } = location;
        internal ListingModel Listing { get; } = listing;
        internal long MarkRevision { get; } = markRevision;
        /// <summary>The text fields by their index in the labels; 4, 5 and 6 are toggles and stay empty.</summary>
        internal readonly TerminalTextField[] Fields =
            [NewField("[N]"), NewField("[E]"), NewField(""), NewField(""), NewField(""), NewField(""), NewField(""), NewField("1"), NewField(AutoDigits)];

        internal string Value(int index) => Fields[index].Text;

        private static TerminalTextField NewField(string value)
        {
            var field = new TerminalTextField();
            field.Set(value, 255);
            return field;
        }

        internal bool Regex, MatchCase;
        internal int Case, Field, Offset, Generation;

        /// <summary>The preview rows the last frame drew: Page Up and Down step by them, so no row is skipped.</summary>
        internal int PageRows = 1;

        /// <summary>Whether the last frame cut or marked a name, so the keys offer F3 (H-12).</summary>
        internal bool ListCut;
        internal IReadOnlyList<RenamePreview>? Rows;
        /// <summary>The preview of the current rules is being computed (C-01's readiness; review round 3, M1).</summary>
        internal bool Computing;
        /// <summary>Stops the preview being computed when the rules change again (L-54).</summary>
        internal CancellationTokenSource? Stop;
        internal RenameRules? RowsFor;
        internal LocalizedText? Problem;
        internal bool Submitting;
    }

    private RenameForm? _rename;

    private void OpenBulkRename() => OpenBulkRename(pathChecked: false);

    private void OpenBulkRename(bool pathChecked)
    {
        if (RefuseInArchive()) return;
        var refused = OperationsMsg.OpenLocalFolderToRenameText;
        if (ExitPending()) return;
        if (Active.Location is not { IsFileSystem: true } location) { _status = refused; return; }
        var items = Active.GetSelection(includeHiddenMarks: false)
            .Where(item => item.Kind is EntryKind.File or EntryKind.Directory).ToArray();
        if (items.Length == 0) { _status = OperationsMsg.MarkFocusFilesFoldersToRenameText; return; }
        if (SessionStateRefusal() is { } busy) { _status = busy; return; }
        if (WaitForListing(OpenBulkRename)) return;
        if (items.Length > MaxBulkRename) { _status = OperationsMsg.RenameAtMostCountItemsAtText(MaxBulkRename); return; }
        if (items.Any(item => item.Parent != location))
        { _status = OperationsMsg.BulkRenameWorksWithinOneFolderText; return; }
        // The folder's refusal stats its path: read off the loop, and the form opens when it passes (review round 3, pages #3).
        if (!pathChecked) { WhenPanelPathAllowed(location.Path, () => OpenBulkRename(pathChecked: true), refused); return; }
        _rename = new RenameForm(items, location, Active, Active.MarkRevision);
        _page = Page.BulkRename;
        RecomputeRenamePreview(typed: false);
    }

    /// <summary>What a person types as the counter's digits so that FileCat takes as many as the last number needs.</summary>
    [Technical]
    private const string AutoDigits = "auto";

    private RenameRules? RenameRulesOf(RenameForm form, out LocalizedText? problem)
    {
        problem = null;
        if (!long.TryParse(form.Value(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out long start))
        { problem = OperationsMsg.CounterStartNotWholeNumberText; return null; }
        // AutoDigits pads every counter to the width of the last one (photo_001 to photo_150), so names sort in order.
        int digits;
        if (form.Value(8).Trim() is "" or AutoDigits)
            digits = Math.Max(1, (start + form.Items.Count - 1).ToString(CultureInfo.InvariantCulture).TrimStart('-').Length);
        else if (!int.TryParse(form.Value(8), NumberStyles.None, CultureInfo.InvariantCulture, out digits) || digits is < 1 or > 18)
        { problem = OperationsMsg.CounterDigitsMustAuto1ToText(AutoDigits); return null; }
        return new RenameRules(form.Value(0), form.Value(1), form.Value(2), form.Value(3), form.Regex, form.MatchCase,
            RenameCases[form.Case], start, 1, digits);
    }

    /// <summary>Runs as a preview's computation starts, for tests that hold it while a key arrives.</summary>
    internal Action? HoldRenamePreviewForTests { get; set; }

    /// <summary>How many previews began checking names on disk, for tests of the typing pause (L-54).</summary>
    internal int RenamePreviewChecksForTests => Volatile.Read(ref _renamePreviewChecks);
    private int _renamePreviewChecks;

    /// <summary>How long typing must pause before the preview checks names on disk (L-54).</summary>
    private static readonly TimeSpan RenamePreviewPause = TimeSpan.FromMilliseconds(150);

    /// <summary>
    /// Names are expanded and checked against the disk off the terminal loop; Enter waits for the current rules. A change of
    /// the rules stops the check under way, and a key typed starts the next only after a short pause, so checks of up to
    /// 10,000 targets never pile up while a rule is typed (L-54).
    /// </summary>
    private void RecomputeRenamePreview(bool typed = true)
    {
        if (_rename is not { } form) return;
        int generation = ++form.Generation;
        form.Rows = null;
        CancelWork(form.Stop);
        form.Stop = null;
        var rules = RenameRulesOf(form, out form.Problem);
        form.Computing = rules is not null;
        if (rules is null) return;
        var files = _jobs.FileOperations;
        var hold = HoldRenamePreviewForTests;
        var stop = form.Stop = new CancellationTokenSource();
        var token = stop.Token;
        TimeSpan pause = typed ? RenamePreviewPause : TimeSpan.Zero;
        _ = Task.Run(async () =>
        {
            IReadOnlyList<RenamePreview>? rows = null;
            LocalizedText? error = null;
            try
            {
                if (pause > TimeSpan.Zero) await Task.Delay(pause, token).ConfigureAwait(false);
                hold?.Invoke();
                token.ThrowIfCancellationRequested();
                var prepared = BulkRenamePlanner.Prepare(form.Items, rules);
                Interlocked.Increment(ref _renamePreviewChecks);
                var occupied = new HashSet<int>();
                foreach (var candidate in prepared.Candidates)
                {
                    token.ThrowIfCancellationRequested();
                    if (files.TryGetInfo(candidate.TargetPath) is not null) occupied.Add(candidate.Index);
                }
                rows = prepared.WithExistingTargets(occupied);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { error = ErrorText.ForPeople(ex); }
            finally { if (token.IsCancellationRequested) stop.Dispose(); }
            _owner.Post(() =>
            {
                if (ReferenceEquals(form.Stop, stop)) form.Stop = null;
                stop.Dispose();
                if (_disposed || _rename != form || generation != form.Generation) return;
                form.Rows = rows;
                form.RowsFor = rules;
                form.Problem = error;
                form.Computing = false;
                Changed?.Invoke();
            });
        });
    }

    private void BulkRenameKey(KeyChord key, string? text)
    {
        if (_rename is not { } form) { _page = Page.Panels; return; }
        if (key == new KeyChord("Escape", KeyMods.None)) { CancelWork(form.Stop); _rename = null; _page = Page.Panels; return; }
        if (form.Submitting) return;
        if (key == new KeyChord("Enter", KeyMods.None)) { SubmitBulkRename(form); return; }
        int fields = RenameFieldLabels.Length;
        // Up and Down move between the fields as Tab and Shift+Tab do, as in the Find and Compare forms (L-65); the preview
        // pages with PgUp and PgDn.
        if (key == new KeyChord("Tab", KeyMods.None) || key == new KeyChord("Down", KeyMods.None))
        { form.Field = (form.Field + 1) % fields; return; }
        if (key == new KeyChord("Tab", KeyMods.Shift) || key == new KeyChord("Up", KeyMods.None))
        { form.Field = (form.Field + fields - 1) % fields; return; }
        switch (key.Key)
        {
            // By the rows the frame drew: a fixed step passed rows a 60-column preview never showed (the twelfth review).
            case "PageDown": form.Offset += Math.Max(1, form.PageRows); return;
            case "PageUp": form.Offset = Math.Max(0, form.Offset - Math.Max(1, form.PageRows)); return;
            // Every old and new name in full (H-12).
            case "F3" when key.Mods == KeyMods.None && form.Rows is { Count: > 0 } all:
                var twins = RenameTwins(all);
                OpenFullNames(OperationsMsg.BulkRenameText, all.Select(row =>
                    row.Problem is { } rowProblem ? Fmt.Gap(FullName(row.OldName), OperationsMsg.MarkedProblemText(rowProblem))
                    : row.Changes ? Fmt.Route(FullName(row.OldName), FullName(row.NewName))
                    : OperationsMsg.SameNameKeptText(FullName(row.OldName), FullName(row.NewName))));
                LocalizedText FullName(string name) => FullNameLine(name, isPath: false, twins.Contains(name), null);
                return;
        }
        bool changed = false;
        if (form.Field is 4 or 5 or 6)
        {
            if (key == new KeyChord("Space", KeyMods.None) || text == " ")
            {
                if (form.Field == 4) form.Regex = !form.Regex;
                else if (form.Field == 5) form.MatchCase = !form.MatchCase;
                else form.Case = (form.Case + 1) % RenameCases.Length;
                changed = true;
            }
        }
        else
        {
            changed = form.Fields[form.Field].Edit(key, text) == TerminalTextField.Result.Changed;
        }
        if (changed) RecomputeRenamePreview();
    }

    private IReadOnlyList<RenamePreview>? _renameTwinsRows;
    private IReadOnlySet<string> _renameTwins = new HashSet<string>();

    /// <summary>The preview's old and new names that differ from another of them only in normalization (M-66).</summary>
    private IReadOnlySet<string> RenameTwins(IReadOnlyList<RenamePreview> rows)
    {
        if (ReferenceEquals(_renameTwinsRows, rows)) return _renameTwins;
        _renameTwinsRows = rows;
        return _renameTwins = TerminalText.NormalizationTwins(rows.SelectMany(row => new[] { row.OldName, row.NewName }));
    }

    private void BulkRenamePaste(string value)
    {
        if (_rename is not { } form || form.Field is 4 or 5 or 6) return;
        string before = form.Fields[form.Field].Text;
        if (form.Fields[form.Field].PasteLine(value) is { } problem) form.Problem = problem;
        else if (form.Fields[form.Field].Text != before) RecomputeRenamePreview();
    }

    private void SubmitBulkRename(RenameForm form)
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        // While the preview is computed, an Enter is noted by C-01's guard and asks first once it shows (review round 3, M1).
        if (form.Computing) return;
        var rules = RenameRulesOf(form, out var problem);
        // Refusals stay on this page, where the preview shows what to change.
        if (rules is null || form.Rows is not { } rows || form.RowsFor != rules)
        { form.Problem = problem ?? OperationsMsg.PreviewStillBeingCheckedPressEnterText(); return; }
        if (rows.Any(row => row.Problem is not null)) { form.Problem = OperationsMsg.ResolveMarkedNamesFirstNothingRenamedText; return; }
        int changes = rows.Count(row => row.Changes);
        if (changes == 0) { form.Problem = OperationsMsg.TheseRulesChangeNoNameText; return; }
        form.Submitting = true;
        var files = _jobs.FileOperations;
        _ = Task.Run(() =>
        {
            // The disk may change after the preview: names and identities are captured again before the job is admitted.
            Dictionary<ItemRef, SourcePathReview>? reviews = null;
            IReadOnlyList<RenamePreview>? latest = null;
            LocalizedText? error = null;
            try
            {
                var prepared = BulkRenamePlanner.Prepare(form.Items, rules);
                var occupied = new HashSet<int>();
                foreach (var candidate in prepared.Candidates)
                    if (files.TryGetInfo(candidate.TargetPath) is not null) occupied.Add(candidate.Index);
                latest = prepared.WithExistingTargets(occupied);
                reviews = [];
                foreach (var row in latest.Where(row => row.Changes))
                {
                    string path = row.Item.FileSystemPath ?? throw Fault.New<IOException>(OperationsMsg.RenamedItemNotDiskText);
                    if (_paths.Refusal(path) is { } refusal) throw Fault.New<IOException>(refusal);
                    reviews[row.Item] = SourcePathReview.Capture(path, files) ?? throw Fault.New<IOException>(OperationsMsg.NameNoLongerExistsText(row.OldName));
                    if (!SourcePathReview.MatchesSelectionMetadata(row.Item, files))
                        throw Fault.New<IOException>(OperationsMsg.NameChangedAfterItListedRefreshText(row.OldName));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { error = ErrorText.ForPeople(ex); }
            _owner.Post(() =>
            {
                if (_disposed || _rename != form) return;
                form.Submitting = false;
                if (error is not null) { form.Problem = error; return; }
                if (latest!.Count != rows.Count || latest.Any(row => row.Problem is not null) ||
                    latest.Where((row, i) => row.NewName != rows[i].NewName).Any())
                {
                    form.Rows = latest;
                    form.Problem = OperationsMsg.NamesChangedDiskSincePreviewReviewText;
                    Changed?.Invoke();
                    return;
                }
                lock (_admission)
                {
                    if (_exitWhenIdle || _foregroundLost) return;
                    try
                    {
                        var job = _jobs.SubmitWithRegistration(new JobRequest
                        {
                            Kind = JobKind.Rename,
                            Sources = form.Items,
                            NewNames = latest.Select(row => row.NewName).ToList(),
                            ExpectedSources = reviews,
                            Description = OperationsMsg.RenameItemsInFolderText(changes, LeafName(form.Location.Path)),
                        }, job => _origins.TryAdd(job, (form.Listing, form.Location, form.MarkRevision)));
                        _status = OperationsMsg.RenamingItemsText(job.ShortId, changes);
                        _rename = null;
                        ClosePage(Page.BulkRename);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
                    { form.Problem = ErrorText.ForPeople(ex); }
                }
                Changed?.Invoke();
            });
        });
    }

    private void DrawBulkRename(TerminalFrame frame)
    {
        if (_rename is not { } form) return;
        // The path is shortened inside its quotes, in the room the line really has (its opening quote was lost).
        frame.PutTitle(PathInRow(path => Fmt.Gap(OperationsMsg.BulkRenameText, OperationsMsg.ItemsInFolderText(form.Items.Count, path)),
            TerminalText.PathEvidence(form.Location.Path), taken: TerminalFrame.TitleMark.Length + 2));
        int half = _width >= 80 ? _width / 2 : _width;
        var labels = RenameFieldLabels;
        // A field keeps eight cells beside a long label.
        int labelWidth = Math.Min(Widest(labels), half - 12);
        for (int i = 0; i < labels.Length; i++)
        {
            bool focused = form.Field == i;
            int row = 1 + (half == _width ? i : i / 2), column = half == _width ? 0 : i % 2 * half;
            var tone = focused ? FrameTone.Target : FrameTone.Default;
            var prefix = TerminalText.InRow(1, focused ? ">" : " ", TerminalText.Row(new TerminalCell(labels[i], labelWidth)));
            if (i is 4 or 5 or 6)
                frame.Put(row, column, TerminalText.InRow(1, prefix, i == 6 ? (TerminalLine)CaseLabel(RenameCases[form.Case])
                    : (i == 4 ? form.Regex : form.MatchCase) ? "[x]" : "[ ]"), focused, limit: half - 1, tone: tone);
            else
            {
                frame.Put(row, column, prefix + " ", focused, limit: half - 1, tone: tone);
                int used = TerminalText.Width(prefix.Text) + 1;
                PutFormField(frame, row, column + used, half - 1 - used, form.Fields[i], focused, tone);
            }
        }
        int top = half == _width ? 1 + labels.Length : 6;
        // The token legend is whole: on two rows where one is too narrow (it was cut at 60 columns).
        TerminalLine tokens = OperationsMsg.RenameTokensText("[N]", "[E]", "[C]", "[P]"), more = OperationsMsg.RenameTokensMoreText("[YMD]", "[hms]", "[N2-5]");
        var legend = TerminalText.InRow(1, tokens, more);
        TerminalLine[] legendRows = TerminalText.Width(legend.Text) <= _width ? [legend] : [tokens, more.Indent(7)];
        for (int i = 0; i < legendRows.Length; i++) frame.Put(top + i, 0, legendRows[i], limit: _width, tone: FrameTone.Muted);
        int listTop = top + legendRows.Length, rows = Math.Max(1, _height - listTop - 3);
        int drawn = rows;
        if (form.Rows is not { } preview)
        {
            if (form.Problem is null) frame.Put(listTop, 0, OperationsMsg.CheckingNewNamesText, tone: FrameTone.Muted);
        }
        else
        {
            // Old and new names, quoted, keep their ends (H-12); twins in normalization show their code points (M-66), and
            // rows that still read alike are marked, the list's last row then saying so.
            int nameWidth = Math.Max(8, (_width - 6) / 2);
            var twins = RenameTwins(preview);
            // The arrow column holds one cell: '→' (drawn as '>' in ASCII), or '>' where the terminal draws '→' wide (M-66),
            // which made each row a cell too wide and cut the end of the new name.
            string changed = TerminalText.Width("→") == 1 ? " → " : " > ";
            RenamePreview[] page = [];
            TerminalLine[] lines = [];
            bool alike = false;
            (form.Offset, drawn) = ScrollReviewList(preview.Count, rows, form.Offset, (start, height) =>
            {
                page = preview.Skip(start).Take(height).ToArray();
                lines = new TerminalLine[page.Length];
                bool cut = false;
                for (int i = 0; i < page.Length; i++)
                {
                    var row = page[i];
                    string arrow = row.Problem is not null ? " ! " : row.Changes ? changed : " = ";
                    string before = TerminalText.NameEvidence(row.OldName, twins.Contains(row.OldName));
                    string after = TerminalText.NameEvidence(row.NewName, twins.Contains(row.NewName));
                    int afterWidth = Math.Max(1, _width - 1 - nameWidth - 3);
                    cut |= TerminalText.Width(before) > nameWidth || row.Problem is null && TerminalText.Width(after) > afterWidth;
                    lines[i] = (" " + TerminalText.PadCell(TerminalText.ReviewCell(before, nameWidth), nameWidth) + arrow +
                        (row.Problem is { } problem ? problem : new TerminalLine(TerminalText.ReviewCell(after, afterWidth)))).Cut(_width);
                }
                alike = MarkAlikeRows(lines, page.Select(row => row.OldName + "\0" + row.NewName).ToArray());
                form.ListCut = cut || alike;
                return alike;
            });
            for (int i = 0; i < lines.Length; i++)
                frame.Put(listTop + i, 0, lines[i],
                    tone: page[i].Problem is not null ? FrameTone.Warning : page[i].Changes ? FrameTone.Default : FrameTone.Muted);
            if (alike && rows > 1) frame.Put(listTop + rows - 1, 0, AlikeNote, limit: _width, tone: FrameTone.Muted);
        }
        // PgUp/PgDn move by the rows drawn, and the range says which rows those are.
        form.PageRows = drawn;
        int problems = form.Rows?.Count(row => row.Problem is not null) ?? 0, changes = form.Rows?.Count(row => row.Changes) ?? 0;
        var verdict = form.Problem ?? (form.Submitting ? OperationsMsg.CapturingIdentitiesText :
            form.Rows is null ? null : problems > 0 ? OperationsMsg.NamesNeedAttentionText(problems) :
            changes == 0 ? OperationsMsg.TheseRulesChangeNoNameText : OperationsMsg.ItemsWillBeRenamedText(changes));
        if (verdict is not null)
            frame.Put(_height - 3, 0, verdict, limit: _width, tone: problems > 0 || form.Problem is not null ? FrameTone.Warning : FrameTone.Muted);
        // The preview's keys have their own row, which also says which rows it shows (a full last page repeated rows unsaid,
        // the thirteenth review); the arrows move between fields (L-65), so only PgUp/PgDn page the preview.
        int from = form.Offset + 1, count = form.Rows?.Count ?? 0, to = Math.Min(count, form.Offset + drawn);
        frame.Put(_height - 2, 0, FitKeys(_width, count == 0 ? OperationsMsg.PreviewKeys()
            : form.ListCut ? OperationsMsg.PreviewKeysCutNames(from, to, count) : OperationsMsg.PreviewKeysRows(from, to, count)), tone: FrameTone.Accent);
        frame.Put(_height - 1, 0, FitKeys(_width, OperationsMsg.EnterRenameUpDownTabField()), tone: FrameTone.Accent);
    }
}
