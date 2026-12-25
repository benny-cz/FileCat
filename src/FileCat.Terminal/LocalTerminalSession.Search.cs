using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.Selection;

namespace FileCat.Terminal;

/// <summary>
/// Find files (Alt+F7): a criteria form and a results page that streams the shared search engine's matches. Results are
/// references to the originals. Going to one opens its folder in the active panel, and F3 reads it after the same checks
/// as the panel viewer. Nothing here changes a file.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class SearchForm
    {
        internal readonly TerminalTextField Names = NewField("*"), Text = NewField("");
        internal bool Subfolders = true, Hidden = true, MatchCase, WholeWords, Regex, Archives;

        /// <summary>What the form asks for, to bind a search to the form its key saw (review round 4, the general rule).</summary>
        internal string State => string.Join("\n", Names.Text, Text.Text, Subfolders, Hidden, MatchCase, WholeWords, Regex, Archives);
        internal int Field;
        internal LocalizedText? Problem;

        private static TerminalTextField NewField(string value)
        {
            var field = new TerminalTextField();
            field.Set(value, 1024);
            return field;
        }
    }

    private sealed class SearchRun(string root, LocalizedText description, SearchSession session, ResultSet results,
        CancellationTokenSource stop)
    {
        internal string Root { get; } = root;
        internal LocalizedText Description { get; } = description;
        internal SearchSession Session { get; } = session;
        internal ResultSet Results { get; } = results;
        internal CancellationTokenSource Stop { get; } = stop;
        /// <summary>The results as the screen lists them, extended as the search appends (M-69).</summary>
        internal List<(ItemRef Item, string Relative)> Rows = [];
        /// <summary>The result set's rewrites when <see cref="Rows"/> was read in full; -1 before the first read.</summary>
        internal long RowsRewrites = -1;
        internal int Index;
        /// <summary>L shows what was not searched and why, in place of the results.</summary>
        internal bool ShowLog;
        internal int LogTop;
        internal long Started = Environment.TickCount64, Ended;
        /// <summary>The search reads file text, so its file count means something.</summary>
        internal bool TextSearch;
        internal Timer? Refresh;
        internal bool Done => Ended != 0;
    }

    private const int SearchTextFields = 2;
    private static LocalizedText[] SearchToggleLabels =>
        [ViewersMsg.SearchSubfoldersText, ViewersMsg.IncludeHiddenItemsText, ViewersMsg.MatchCaseText, ViewersMsg.WholeWordsText, ViewersMsg.RegularExpressionText,
            ViewersMsg.InsideArchivesNamesOnlyText];
    private readonly SearchForm _searchForm = new();
    private SearchRun? _search;

    private void OpenSearchForm() => OpenSearchForm(pathChecked: false);

    private void OpenSearchForm(bool pathChecked)
    {
        var refused = ViewersMsg.OpenFolderToSearchText;
        if (ExitPending()) return;
        if (Active.Location is not { } location ||
            (!location.IsFileSystem && !InArchiveLocation(location)) || OuterPath(location) is not { } outer)
        { _status = refused; return; }
        // The folder's, or the archive file's, refusal stats its path: read off the loop (review round 3, pages #3).
        if (!pathChecked) { WhenPanelPathAllowed(outer, () => OpenSearchForm(pathChecked: true), refused); return; }
        _searchForm.Problem = null;
        _page = Page.SearchForm;
    }

    private void SearchFormKey(KeyChord key, string? text)
    {
        var form = _searchForm;
        int fields = SearchTextFields + SearchToggleLabels.Length;
        // A search still running is shown again, not left reading out of sight (L-43).
        if (key == new KeyChord("Escape", KeyMods.None)) { _page = _search is { Done: false } ? Page.SearchResults : Page.Panels; return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { StartSearch(); return; }
        if (key == new KeyChord("F2", KeyMods.None) && _search is { } recent)
        {
            UpdateRows(recent);
            recent.Index = Math.Clamp(recent.Index, 0, Math.Max(0, recent.Rows.Count - 1));
            _page = Page.SearchResults;
            return;
        }
        if (key == new KeyChord("Down", KeyMods.None) || key == new KeyChord("Tab", KeyMods.None))
        { form.Field = (form.Field + 1) % fields; return; }
        if (key == new KeyChord("Up", KeyMods.None) || key == new KeyChord("Tab", KeyMods.Shift))
        { form.Field = (form.Field + fields - 1) % fields; return; }
        // The arrows move between fields, so the text fields recall their history with Ctrl+P and Ctrl+N (M-36).
        if (key == new KeyChord("P", KeyMods.Ctrl) || key == new KeyChord("N", KeyMods.Ctrl))
        {
            if (form.Field < SearchTextFields &&
                RecallEntry(form.Field == 0 ? TerminalPromptHistory.FindNames : TerminalPromptHistory.FindText,
                    form.Field == 0 ? form.Names : form.Text, older: key.Key == "P") == PromptOutcome.Changed)
                form.Problem = null;
            return;
        }
        if (form.Field >= SearchTextFields)
        {
            if (key == new KeyChord("Space", KeyMods.None) || text == " ")
            {
                switch (form.Field - SearchTextFields)
                {
                    case 0: form.Subfolders = !form.Subfolders; break;
                    case 1: form.Hidden = !form.Hidden; break;
                    case 2: form.MatchCase = !form.MatchCase; break;
                    case 3: form.WholeWords = !form.WholeWords; break;
                    case 4: form.Regex = !form.Regex; break;
                    case 5:
                        if (!InArchive(Active)) form.Archives = !form.Archives;
                        else form.Problem = ViewersMsg.AlreadyInsideArchiveThisSearchStaysText;
                        break;
                }
                if (form.Field != SearchTextFields + 5 || !InArchive(Active)) form.Problem = null;
            }
            return;
        }
        var field = form.Field == 0 ? form.Names : form.Text;
        if (field.Edit(key, text) == TerminalTextField.Result.Changed) form.Problem = null;
    }

    private void SearchPaste(string value)
    {
        var form = _searchForm;
        if (form.Field >= SearchTextFields) return;
        form.Problem = (form.Field == 0 ? form.Names : form.Text).PasteLine(value);
    }

    /// <summary>Whether a search is still reading, for tests of where Esc from the form goes (L-43).</summary>
    internal bool SearchRunningForTests => _search is { Done: false };

    /// <summary>Why the last key on the results page did nothing (F3 on a folder or a link); cleared by the next key.</summary>
    private LocalizedText? _searchNotice;

    private void StartSearch() => StartSearch(pathChecked: false);

    private void StartSearch(bool pathChecked)
    {
        var form = _searchForm;
        var refused = ViewersMsg.OpenFolderToSearchText;
        if (Active.Location is not { } location ||
            (!location.IsFileSystem && !InArchiveLocation(location)) || OuterPath(location) is not { } outer)
        { form.Problem = refused; return; }
        // The folder's, or the archive file's, refusal stats its path: read off the loop (review round 3, past pages #3's list).
        if (!pathChecked)
        {
            // Bound to the form as its key saw it: a field changed meanwhile is another search (review round 4).
            var asNow = PageAsNow();
            string state = form.State;
            WhenPathAllowed(outer, () => asNow() && form.State == state, () => StartSearch(pathChecked: true), refused,
                problem: new(() => form.Problem, value => form.Problem = value));
            return;
        }
        bool inside = !location.IsFileSystem;
        if (!Mask.TryParse(string.IsNullOrWhiteSpace(form.Names.Text) ? "*" : form.Names.Text, out var names, out var maskError))
        { form.Problem = Fmt.LabelValue(ViewersMsg.NamesFieldText, maskError!); return; }
        // Inside an archive the toggle cannot be turned off, so the advice is the one that can be followed (L-42).
        if ((form.Archives || inside) && form.Text.Text.Length > 0)
        {
            form.Problem = inside ? ViewersMsg.InsideArchiveFindMatchesMemberNamesText
                : ViewersMsg.ArchiveSearchMatchesMemberNamesOnlyText;
            return;
        }
        var query = new SearchQuery
        {
            Roots = [inside ? OuterPath(location)! : location.Path],
            ArchiveRoot = inside ? location : null,
            Names = names,
            Text = form.Text.Text.Length == 0 ? null : form.Text.Text,
            MatchCase = form.MatchCase,
            WholeWords = form.WholeWords,
            Regex = form.Regex,
            Recursive = form.Subfolders,
            IncludeHidden = form.Hidden,
            IncludeDirectories = form.Text.Text.Length == 0,
            Archives = (inside || form.Archives) && form.Text.Text.Length == 0 ? new ProviderArchiveMembers(_providers) : null,
            ResultArchives = new ProviderArchiveMembers(_providers),
        };
        if (!SearchSession.TryValidate(query, out var error)) { form.Problem = error; return; }
        if (form.Names.Text.Length > 0 && form.Names.Text != "*") _history.Remember(TerminalPromptHistory.FindNames, form.Names.Text);
        if (form.Text.Text.Length > 0) _history.Remember(TerminalPromptHistory.FindText, form.Text.Text);
        StopSearch();
        var results = new ResultSet("terminal-find-" + Guid.NewGuid().ToString("N"), ViewersMsg.FindText, query.Describe());
        var stop = new CancellationTokenSource();
        var run = new SearchRun(DisplayPath(Active), query.Describe(), new SearchSession(query, results, _io), results, stop)
            { TextSearch = query.Text is not null };
        _search = run;
        _page = Page.SearchResults;
        run.Refresh = new Timer(_ => _owner.Post(() => RefreshSearch(run)), null, 150, 150);
        _ = Task.Factory.StartNew(() =>
        {
            try { run.Session.Run(stop.Token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { lock (run.Results.Issues) run.Results.Issues.Add(ErrorText.ForPeople(ex)); }
            finally { _owner.Post(() => FinishSearch(run)); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void RefreshSearch(SearchRun run)
    {
        if (_disposed || _search != run) return;
        if (UpdateRows(run)) Changed?.Invoke();
    }

    /// <summary>
    /// Brings the run's rows up to date (M-69): only what the search appended since the last pass is copied, so each
    /// refresh of a growing result set costs its new rows, not two copies of a million. A removal or a replacement through
    /// the set reads it again in full. Returns whether the rows changed.
    /// </summary>
    private static bool UpdateRows(SearchRun run) => UpdateRows(run.Results, ref run.Rows, ref run.RowsRewrites);

    /// <summary>
    /// <paramref name="rows"/>, a copy of <paramref name="results"/> taken at <paramref name="rewrites"/>, brought up to
    /// date: extended with what was appended since, or read again in full when the set was rewritten meanwhile.
    /// </summary>
    internal static bool UpdateRows(ResultSet results, ref List<(ItemRef Item, string Relative)> rows, ref long rewrites)
    {
        var (added, now) = results.SnapshotFrom(rows.Count);
        if (now != rewrites)
        {
            (rows, rewrites) = results.SnapshotFrom(0);
            return true;
        }
        rows.AddRange(added);
        return added.Count > 0;
    }

    private void FinishSearch(SearchRun run)
    {
        run.Refresh?.Dispose();
        run.Refresh = null;
        if (run.Ended == 0) run.Ended = Environment.TickCount64;
        if (_disposed || _search != run) return;
        UpdateRows(run);
        Changed?.Invoke();
    }

    private void StopSearch()
    {
        if (_search is not { } run) return;
        run.Stop.Cancel();
        run.Refresh?.Dispose();
        run.Refresh = null;
    }

    private void SearchResultsKey(KeyChord key)
    {
        if (_search is not { } run) { _page = Page.Panels; return; }
        int count = run.Rows.Count, page = Math.Max(1, _height - 6);
        if (!run.Done && (key == new KeyChord("C", KeyMods.None) || key == new KeyChord("C", KeyMods.Ctrl)))
        { StopSearch(); _status = ViewersMsg.SearchStoppedResultsSoFarStayText; return; }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (!run.Done) { StopSearch(); _status = ViewersMsg.SearchStoppedAltF7ThenF2ShowsText(); }
            _page = Page.Panels;
            return;
        }
        if (!run.Done && key == new KeyChord("S", KeyMods.None)) { run.Session.SkipCurrentFolder(); return; }
        if (key == new KeyChord("L", KeyMods.None))
        {
            run.ShowLog = !run.ShowLog;
            run.LogTop = 0;
            return;
        }
        if (run.ShowLog)
        {
            int logPage = Math.Max(1, _height - 6);
            run.LogTop = key.Key switch
            {
                "Down" => run.LogTop + 1, "Up" => run.LogTop - 1, "PageDown" => run.LogTop + logPage,
                "PageUp" => run.LogTop - logPage, "Home" => 0, "End" => int.MaxValue / 2, _ => run.LogTop,
            };
            run.LogTop = Math.Clamp(run.LogTop, 0, Math.Max(0, run.Session.Log.Count - logPage));
            return;
        }
        if (key == new KeyChord("P", KeyMods.None))
        {
            if (!run.Done) { _searchNotice = ViewersMsg.WaitFindToFinishPressCText(); return; }
            // The result-set provider comes with the working-sets file: without one, say so rather than throw ("No provider
            // for scheme").
            if (!_providers.TryGet(Schemes.ResultSet, out var registered) || registered is not ResultSetProvider provider)
            { _searchNotice = ViewersMsg.ResultSetPanelProviderUnavailableText; return; }
            provider.Adopt(run.Results);
            _page = Page.Panels;
            NavigateActive(ResultSetProvider.LocationOf(run.Results));
            _status = run.Results.IsComplete ? ViewersMsg.FindResultsOpenedText(run.Results.Count)
                : ViewersMsg.PartialFindResultsOpenedText(run.Results.Count);
            return;
        }
        if (_keymap.Resolve(key, CommandContext.Panel) == CommandIds.FindFiles || run.Done && key == new KeyChord("F", KeyMods.None))
        { _page = Page.SearchForm; return; }
        _searchNotice = null;
        switch (key.Key)
        {
            case "Down" when key.Mods == KeyMods.None: run.Index++; break;
            case "Up" when key.Mods == KeyMods.None: run.Index--; break;
            case "PageDown": run.Index += page; break;
            case "PageUp": run.Index -= page; break;
            case "Home": run.Index = 0; break;
            case "End": run.Index = count - 1; break;
        }
        run.Index = Math.Clamp(run.Index, 0, Math.Max(0, count - 1));
        if (count == 0) return;
        var (item, _) = run.Rows[run.Index];
        string? path = item.FileSystemPath;
        if (_keymap.Resolve(key, CommandContext.Panel) == CommandIds.AddToWorkingSet ||
            key == new KeyChord("W", KeyMods.Alt))
        { OpenWorkingSets(explicitItems: [item]); return; }
        if (_keymap.Resolve(key, CommandContext.Panel) == CommandIds.Copy)
        { OpenReferencedTransfer(item, JobKind.Copy, null, message => _searchNotice = message); return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            int index = run.Index;
            var asNow = PageAsNow();
            GoToResultChecked(item, () => asNow() && ReferenceEquals(_search, run) && run.Index == index,
                new(() => _searchNotice, value => _searchNotice = value));
            return;
        }
        string? command = _keymap.Resolve(key, CommandContext.Panel);
        if (command is CommandIds.View or CommandIds.ViewAlternate)
        {
            if (item.Kind != EntryKind.File) { _searchNotice = ViewersMsg.F3ReadsFilesEnterOpensFolderText(); return; }
            if (item.Flags.HasFlag(EntryFlags.Link))
            { _searchNotice = ViewersMsg.ThisResultLinkF3DoesNotText(); return; }
            if ((item.Flags & (EntryFlags.Protected | EntryFlags.Unavailable)) != 0)
            { _searchNotice = ViewersMsg.ThisArchiveMemberProtectedUnsafeItText; return; }
            void View()
            {
                if (path is not null)
                    OpenViewerAt(path, item.Size, item.Modified, command == CommandIds.ViewAlternate, Page.SearchResults);
                else
                {
                    var provider = _providers.For(item.Parent);
                    OpenViewerWith(() => new ArchiveMemberContent(provider.OpenContent(item) ??
                            throw Fault.New<IOException>(ViewersMsg.ThisMemberCannotReadFromItsText)),
                        command == CommandIds.ViewAlternate, Page.SearchResults,
                        ViewersMsg.ReadingResultFromItsArchiveText, ViewerSubject.ArchiveMember);
                }
            }
            // The result's folder, or its archive file, is checked off the loop, and the viewer opens when it passes
            // (review round 3, past pages #3's list).
            if ((item.Parent.IsFileSystem || InArchiveLocation(item.Parent)) && OuterPath(item.Parent) is { } outer)
            {
                // Bound to the result its key saw: the focus moved meanwhile, the viewer does not open (review round 4).
                var asNow = PageAsNow();
                int index = run.Index;
                WhenPathAllowed(outer, () => asNow() && ReferenceEquals(_search, run) && run.Index == index, View,
                    problem: new(() => _searchNotice, value => _searchNotice = value));
            }
            else if (LocationRefusal(item.Parent) is { } refusal) _searchNotice = refusal;
            else View();
        }
    }

    private static LocalizedText ResultGone => ViewersMsg.ResultGoneText;

    /// <summary>Whether a result's folder, or its archive's file, is still there; it stats them.</summary>
    private LocalizedText? ResultParentProblem(ItemRef item) =>
        item.Parent.IsFileSystem && !TerminalLocalFacts.IsOrdinaryDirectory(item.Parent.Path) ||
        !item.Parent.IsFileSystem && _remote?.Owns(item.Parent) != true &&
        !TerminalLocalFacts.IsOrdinaryFile(OuterPath(item.Parent) ?? "") ? ResultGone : null;

    /// <summary>
    /// Enter on a result: its folder's, or archive file's, refusal and kind are read off the loop, and the panel goes there
    /// when they pass and <paramref name="current"/> still holds (review round 4, #7).
    /// </summary>
    private void GoToResultChecked(ItemRef item, Func<bool> current, ProblemLine problem) =>
        WhenLocationAllowed(item.Parent, current, () => GoToResult(item, pathChecked: true), also: () => ResultParentProblem(item),
            problem: problem);

    /// <summary>Open the result's folder in the active panel with the result focused (a folder result's parent too).</summary>
    private void GoToResult(ItemRef item, bool freshExactFocus = false, bool pathChecked = false)
    {
        if (!pathChecked)
        {
            if (LocationRefusalShown(item.Parent) is { } refusal) { _status = refusal; return; }
            if (ResultParentProblem(item) is { } gone) { _status = gone; return; }
        }
        _status = ViewersMsg.FoundPathText(TerminalEvidence.Path(ResultPath(item)));
        // Refresh preserves the panel's old focus when the folder is already open. For a transfer we need the
        // selected result's exact identity (including an archive occurrence) after a fresh listing instead.
        if (freshExactFocus && Active.Location == item.Parent) Active.Load(item.Parent);
        else NavigateActive(item.Parent);
        Active.FocusItem(item);
        _page = Page.Panels;
    }

    private string ResultPath(ItemRef item) => Path.Join(_providers.For(item.Parent).GetDisplayPath(item.Parent), item.Name);

    private void DrawSearchForm(TerminalFrame frame)
    {
        var form = _searchForm;
        frame.PutTitle(ViewersMsg.FindFilesTitleText);
        bool inside = InArchive(Active);
        string root = DisplayPath(Active);
        var lookIn = ViewersMsg.LookInLabelText;
        PutPathEnd(frame, 2, lookIn, ValueColumn(lookIn), TerminalText.PathEvidence(root), FrameTone.Target, spare: 0);
        LocalizedText[] labels = [ViewersMsg.NamesFieldText, ViewersMsg.TextFieldText];
        int fieldColumn = ValueColumn(labels);
        TerminalTextField[] fields = [form.Names, form.Text];
        for (int i = 0; i < SearchTextFields; i++)
        {
            bool focused = form.Field == i;
            var tone = focused ? FrameTone.Target : FrameTone.Default;
            var prefix = (focused ? "> " : "  ") + ((TerminalLine)labels[i]).Pad(fieldColumn) + " ";
            if (focused) frame.Focus = (0, 4 + i); // Where screen readers follow the focus (M-65).
            frame.Put(4 + i, 0, prefix.Pad(_width), focused, tone: tone);
            PutFormField(frame, 4 + i, prefix.Width, _width - prefix.Width - 1, fields[i], focused, tone);
        }
        bool[] toggles = [form.Subfolders, form.Hidden, form.MatchCase, form.WholeWords, form.Regex, form.Archives];
        for (int i = 0; i < toggles.Length; i++)
        {
            bool focused = form.Field == SearchTextFields + i;
            var label = inside && i == 5 ? ViewersMsg.CurrentArchiveFolderAlreadyInsideText : SearchToggleLabels[i];
            frame.Put(7 + i, 0, CheckBox(focused, inside && i == 5 || toggles[i], label), focused,
                tone: focused ? FrameTone.Target : FrameTone.Default);
        }
        int note = 14;
        if (_height - 2 - note <= 2)
        {
            frame.Put(note++, 0, TerminalText.InRow(2, ViewersMsg.NamesMasksText(ExampleMasks), ViewersMsg.BarExcludesText("|"),
                ViewersMsg.RegexAllowedText(ExampleRegex)), tone: FrameTone.Muted);
            if (note < _height - 2)
                frame.Put(note, 0, ViewersMsg.TextEmptyNamesOnlyLinksClosedText, tone: FrameTone.Muted);
        }
        else
            foreach (var line in TerminalText.WordWrap(ViewersMsg.FindFormHelpText(ExampleMasks, "|", ExampleRegex), Math.Max(20, _width - 1)))
                if (note < _height - 2) frame.Put(note++, 0, line, tone: FrameTone.Muted);
        if (form.Problem is { } problem) frame.Put(_height - 2, 0, problem, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, FitKeys(_width, _search is not null ? ViewersMsg.FindFormKeysWithResults() : ViewersMsg.FindFormKeys()),
            tone: FrameTone.Accent);
    }

    /// <summary>What the form's help gives as examples of the field Names.</summary>
    [Technical]
    private const string ExampleMasks = "*.log;*.txt", ExampleRegex = "/regex/";

    private void DrawSearchResults(TerminalFrame frame)
    {
        if (_search is not { } run) return;
        var session = run.Session;
        // What was typed and where, as the form's fields show them: on Windows the folder with single separators (H-17).
        frame.PutTitle(Fmt.Gap(ViewersMsg.FindTitleText, TerminalEvidence.WithValues(run.Description, value => TerminalText.FieldEvidence(value))));
        long elapsed = (run.Done ? run.Ended : Environment.TickCount64) - run.Started;
        // Files are counted only when their text is read; a name search counts the folders it read.
        long read = Interlocked.Read(ref session.FilesExamined);
        var counts = TerminalText.InRow(2, ViewersMsg.CountFoundText(session.Matches),
            ViewersMsg.FoldersReadText(Interlocked.Read(ref session.FoldersVisited)),
            run.TextSearch ? ViewersMsg.FilesSearchedText(read) : null, ViewersMsg.ElapsedSecondsText(elapsed / 1000.0));
        LocalizedText Searching(string evidence) => ViewersMsg.SearchingFolderText(TerminalEvidence.Escaped(evidence));
        var state = !run.Done ? Searching(TerminalText.TailCell(TerminalText.PathEvidence(session.CurrentFolder ?? run.Root),
                Math.Max(10, _width - TerminalText.Width(counts.Text) - TerminalText.Width(Searching("")) - 4)))
            // A stopped search says why (L-40): C, the folder limit, or what its log records (L shows it).
            : run.Stop.IsCancellationRequested ? ViewersMsg.StoppedByKeyText()
            : session.StoppedEarly ? Interlocked.Read(ref session.FoldersVisited) >= FileCat.Core.Search.SearchSession.MaxTraversalFolders
                ? ViewersMsg.StoppedAtFolderLimitText(FileCat.Core.Search.SearchSession.MaxTraversalFolders)
                : ViewersMsg.StoppedEarlySeeLogText()
            : ViewersMsg.SearchDoneText;
        bool stopped = run.Done && (run.Stop.IsCancellationRequested || session.StoppedEarly);
        frame.Put(1, 0, TerminalText.InRow(2, state, counts), tone: !run.Done ? FrameTone.Muted : stopped ? FrameTone.Warning : FrameTone.Success);
        var unreadPaths = session.Inaccessible;
        int unread = unreadPaths.Count;
        if (unread > 0)
        {
            // The count and the key fit any width; the first path takes what is left, cut in its middle.
            LocalizedText Unread(string evidence) => run.ShowLog ? ViewersMsg.NotSearchedShowResultsText(unread, TerminalEvidence.Escaped(evidence))
                : ViewersMsg.NotSearchedListedText(unread, TerminalEvidence.Escaped(evidence));
            frame.Put(2, 0, Unread(TerminalText.TailCell(TerminalText.PathEvidence(unreadPaths[0]), Math.Max(8, _width - 1 - TerminalText.Width(Unread(""))))),
                limit: _width, tone: FrameTone.Warning);
        }
        else if (run.Done && run.Results.IsComplete) frame.Put(2, 0, ViewersMsg.EveryFolderUnderRootReadText, tone: FrameTone.Muted);
        int listTop = 3, page = Math.Max(1, _height - 6);
        if (run.ShowLog)
        {
            var log = session.Log;
            // While the search runs, nothing skipped yet is all the log can say (L-43).
            if (log.Count == 0) frame.Put(listTop, 0, run.Done ? ViewersMsg.EveryFolderUnderRootReadText
                : ViewersMsg.NothingSkippedSoFarSearchStillText, tone: FrameTone.Muted);
            for (int i = run.LogTop; i < Math.Min(log.Count, run.LogTop + page); i++)
                // Each path quoted, its separators single (H-17); the reason as a message.
                frame.Put(listTop + i - run.LogTop, 0, log[i].Describe(TerminalText.PathEvidence, static detail => detail), limit: _width,
                    tone: log[i].Kind == SearchLogKind.Inaccessible ? FrameTone.Warning : FrameTone.Muted);
            frame.Put(_height - 1, 0, ViewersMsg.LResultsUpDownPgUpPgDnText(), tone: FrameTone.Accent);
            return;
        }
        if (run.Rows.Count == 0)
            frame.Put(listTop, 0, run.Done ? ViewersMsg.NothingMatchedText : ViewersMsg.NothingYetText, tone: FrameTone.Muted);
        run.Index = Math.Clamp(run.Index, 0, Math.Max(0, run.Rows.Count - 1));
        // Where the results are more than their rows, the focused one's position at the end of the counts' row (I-13).
        PutListPosition(frame, 1, run.Index, run.Rows.Count, page);
        int first = Math.Clamp(run.Index - page / 2, 0, Math.Max(0, run.Rows.Count - page));
        bool wide = _width >= 80;
        int meta = wide ? 30 : 11;
        for (int i = first; i < Math.Min(run.Rows.Count, first + page); i++)
        {
            var (item, relative) = run.Rows[i];
            bool selected = i == run.Index;
            // A click chooses the result; a double click goes to it, as Enter does (L-66).
            int clicked = i;
            ClickRow(listTop + i - first, () => { run.Index = clicked; _searchNotice = null; },
                () => DispatchPageKey(new KeyChord("Enter", KeyMods.None), null));
            // The relative folder in the platform's own separator (L-41), each separator shown as itself (H-17); a folder
            // still ends in "/", the panels' ls -F mark.
            string name = ShownRelativeName(relative, item.Name) + (item.Kind == EntryKind.Directory ? "/" : "");
            TerminalLine size = item.Kind == EntryKind.Directory ? "<DIR>"
                : item.Size >= 0 ? (TerminalLine)LocalizedText.Of(MessageArg.Size(item.Size, SizeStyle.Binary)) : "?";
            string when = item.Modified > 0
                ? new DateTime(item.Modified, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "";
            var tail = wide ? size.PadStart(12) + "  " + TerminalText.PadCell(when, 16) : size.PadStart(10);
            int nameWidth = Math.Max(8, _width - meta - 3);
            frame.Put(listTop + i - first, 0,
                (selected ? "> " : "  ") + TerminalText.PadCell(TerminalText.TailCell(name, nameWidth), nameWidth) +
                " " + tail, selected, tone: FrameTone.Default);
            // Folders in the folder role, as in the panels and in disk usage (M-37).
            if (!selected && item.Kind == EntryKind.Directory)
                frame.Put(listTop + i - first, 2, TerminalText.TailCell(name, nameWidth), limit: nameWidth,
                    role: TerminalRole.Folder);
        }
        // Every key on one row where it fits; else on two rows, as the viewer does, so none is dropped at 80 columns (L-40).
        var all = run.Done
            ? ViewersMsg.PPanelEnterGoF3ViewText()
            : ViewersMsg.EnterGoF3ViewF5CopyText();
        bool oneRow = TerminalText.Width(all) <= _width;
        int noticeRow = oneRow ? _height - 2 : _height - 3;
        // A refusal (F3 on a folder or a link) shows here until the next move; otherwise the focused result's path.
        if (_searchNotice is { } notice)
            frame.Put(noticeRow, 0, notice, limit: _width, tone: FrameTone.Warning);
        else if (run.Rows.Count > 0)
        {
            var (current, _) = run.Rows[run.Index];
            frame.Put(noticeRow, 0, TerminalText.TailCell(TerminalText.PathEvidence(ResultPath(current)), _width),
                tone: FrameTone.Muted);
        }
        if (oneRow) frame.Put(_height - 1, 0, all, tone: FrameTone.Accent);
        else
        {
            // The upper key row names chords as this host delivers them, as the key row does (H-14).
            frame.Put(_height - 2, 0, HostText(FitKeys(_width, ViewersMsg.EnterGoF3ViewF5CopyOne())), limit: _width, tone: FrameTone.Accent);
            frame.Put(_height - 1, 0, run.Done
                ? FitKeys(_width, ViewersMsg.PPanelLGapsFNew())
                : FitKeys(_width, ViewersMsg.SSkipCCtrlCStopL()), tone: FrameTone.Accent);
        }
    }

    private void DisposeSearch()
    {
        StopSearch();
        _search = null;
    }
}
