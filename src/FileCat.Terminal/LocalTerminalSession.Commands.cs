using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Terminal.Messages;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private static LocalizedText CommandFolderRequired => SessionMsg.CommandFolderRequiredText;
    private readonly IFileSystemOperations _commandFiles;
    private readonly string? _commandSettingsPath;
    private readonly TerminalCommandSettings _commandSettings;
    private CommandDraft? _command;
    private OpenerReview? _opener;

    /// <param name="line">The line that stays open under the panels, whose text this command is; null for a page of its own.</param>
    private sealed class CommandDraft(ListingModel listing, string folder, bool oneShot, TerminalCommandLine? line = null)
    {
        private readonly PageMessage _problem = new();
        internal ListingModel Listing { get; } = listing;
        internal string Folder { get; } = folder;
        internal bool OneShot { get; } = oneShot;
        internal TerminalCommandLine Input { get; } = line ?? new();
        /// <summary>The panels are back only after a key, so the command's output can be read; ; returns at once.</summary>
        internal bool Waits { get; } = oneShot || line is not null;
        internal bool Checking { get; set; } = true;
        /// <summary>The path check that this command waits for.</summary>
        internal int Check { get; init; }
        internal bool Running { get; set; }
        internal TerminalHandoff? Handoff { get; set; }
        internal string? FolderIdentity { get; set; }
        internal LocalizedText? Problem { get => _problem.Text; set => _problem.Text = value; }
        /// <summary>The problem as the screen shows it, escaped once.</summary>
        internal LocalizedText? ProblemShown => _problem.Shown;
        internal PreparedCommand? Prepared { get; set; }
    }

    private sealed record PreparedCommand(string Expanded, EntryStore Store, int Focused, long Marks, Mask? Filter)
    {
        internal bool Matches(ListingModel listing) => ReferenceEquals(listing.Store, Store) &&
            listing.FocusedStoreIndex == Focused && listing.MarkRevision == Marks && Equals(listing.Filter, Filter) &&
            listing.State == ListingState.Complete && !listing.IsRefreshing;
    }

    private sealed record OpenerBinding(string Program, string ProgramIdentity, string ItemIdentity,
        string FolderIdentity, string[] Arguments)
    {
        internal bool Matches(OpenerBinding other) => Program == other.Program && ProgramIdentity == other.ProgramIdentity &&
            ItemIdentity == other.ItemIdentity && FolderIdentity == other.FolderIdentity &&
            Arguments.SequenceEqual(other.Arguments, StringComparer.Ordinal);
    }

    private sealed class OpenerReview(ListingModel listing, string folder, string name, int focused)
    {
        internal ListingModel Listing { get; } = listing;
        internal string Folder { get; } = folder;
        internal string Name { get; } = name;
        internal string Path { get; } = System.IO.Path.Join(folder, name);
        internal EntryStore Store { get; } = listing.Store;
        internal int Focused { get; } = focused;
        internal bool Checking { get; set; } = true;
        internal OpenerBinding? Binding { get; set; }
        internal LocalizedText? Problem { get; set; }
        internal int Offset { get; set; }
    }

    private string? CommandFolder() => Active.Location is { IsFileSystem: true } location && !InArchive(Active)
        ? location.Path : null;

    private (string? Identity, LocalizedText? Problem) CommandFolderBinding(string folder)
    {
        if (OperatingSystem.IsWindows() && (folder.StartsWith(@"\\", StringComparison.Ordinal) ||
            folder.StartsWith("//", StringComparison.Ordinal)))
            return (null, SessionMsg.System32CmdexeNeedsLocalDrivePathText);
        if (_paths.Refusal(folder) is { } refusal) return (null, refusal);
        if (!TerminalLocalFacts.IsOrdinaryDirectory(folder) || _commandFiles.GetFileIdentity(folder) is not { } identity)
            return (null, SessionMsg.CommandFolderUnavailableCannotIdentifiedText);
        return (identity, null);
    }

    private void OpenCommandLine(bool oneShot = false, bool insertName = false)
    {
        if (!CanHandOff(out var refusal)) { _status = refusal; return; }
        if (CommandFolder() is not { } folder) { _status = CommandFolderRequired; return; }
        var draft = new CommandDraft(Active, folder, oneShot);
        _command = draft;
        _page = Page.CommandLine;
        // It ends the checks that earlier keys began, as every new one does. But no later one ends it: a cd typed here has a
        // check of its own, and after its refusal the next command still needs this answer.
        _pathCheck++;
        RunLaneCheck(folder, () => CommandFolderBinding(folder), (answer, late) =>
        {
            draft.Checking = false;
            if (late is not null) draft.Problem = late.Shown;
            else
            {
                draft.FolderIdentity = answer.Identity;
                // What a key said meanwhile stays: a cd's refusal, or why no name was inserted.
                if (answer.Problem is { } problem) draft.Problem = problem;
            }
            Changed?.Invoke();
        }, wanted: () => ReferenceEquals(_command, draft));
        if (insertName) InsertCommandName(draft);
    }

    private void InsertCommandName(CommandDraft draft)
    {
        draft.Problem = FocusedCommandName() is { } name ? draft.Input.InsertName(name) :
            SessionMsg.FocusItemOtherThanParentRowText;
    }

    private string? FocusedCommandName() => Active.TryGetFocused(out var entry) && entry.Kind != EntryKind.Parent ? entry.Name : null;

    private void CommandLineKey(KeyChord key, string? text)
    {
        if (_command is not { } draft) return;
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            if (draft.Prepared is not null) { draft.Prepared = null; return; }
            _command = null;
            _page = Page.Panels;
            return;
        }
        if (draft.Running) return;
        if (draft.Prepared is { } prepared)
        {
            // A held Enter from the edit cannot approve this review.
            if (key == new KeyChord("R", KeyMods.None)) LaunchCommand(draft, prepared);
            return;
        }
        if (key == new KeyChord("F2", KeyMods.None))
        {
            OpenCommandPalette(SessionMsg.CommandActionsText, [new("", SessionMsg.InsertFocusedNameText, default, () => InsertCommandName(draft))]);
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            // A cd moves the panel. After !, the line is reviewed as it is and goes to the shell.
            if (!draft.OneShot && FolderOfCd(draft.Input) is { } change)
            {
                var typed = draft.Input.Save();
                var problem = ChangeFolder(change, new FolderMove(() => ReferenceEquals(_command, draft) && IsLive(Page.CommandLine) &&
                        CommandLocationMatches(draft) && typed.Same(draft.Input.Save()),
                    () => { _command = null; _page = Page.Panels; }, () => { }, new ProblemLine(() => draft.Problem, value => draft.Problem = value)));
                if (problem is not null) draft.Problem = problem;
            }
            else PrepareCommand(draft);
            return;
        }
        if (draft.Input.Field.Edit(key, text) == TerminalTextField.Result.Changed && draft.FolderIdentity is not null) draft.Problem = null;
    }

    private void PasteCommand(string text)
    {
        if (_command is not { Prepared: null, Running: false } draft) return;
        draft.Problem = PasteCommandText(draft.Input, text);
    }

    private static LocalizedText? PasteCommandText(TerminalCommandLine line, string text) =>
        text.TrimEnd('\r', '\n').Any(char.IsControl) ? SessionMsg.PasteSingleCommandWithoutControlCharactersText
            : line.Field.PasteLine(text);

    private bool CommandLocationMatches(CommandDraft draft) => ReferenceEquals(Active, draft.Listing) &&
        string.Equals(CommandFolder(), draft.Folder, StringComparison.Ordinal);

    private void PrepareCommand(CommandDraft draft)
    {
        if (draft.Checking) return;
        if (draft.FolderIdentity is null) { draft.Problem ??= CommandFolderRequired; return; }
        if (!CommandLocationMatches(draft) || Active.State != ListingState.Complete || Active.IsRefreshing)
        { draft.Problem = SessionMsg.ActiveListingChangedRefreshingReviewCurrentText; return; }
        if (string.IsNullOrWhiteSpace(draft.Input.Field.Text)) { draft.Problem = SessionMsg.TypeCommandFirstText; return; }
        (string Expanded, LocalizedText? Problem) expansion;
        try { expansion = draft.Input.Expand(FocusedCommandName(), VisibleCommandNames); }
        catch (InvalidDataException unavailable) { draft.Problem = ErrorText.ForPeople(unavailable); return; }
        var (expanded, problem) = expansion;
        draft.Problem = problem;
        if (problem is not null) return;
        var prepared = new PreparedCommand(expanded, Active.Store, Active.FocusedStoreIndex, Active.MarkRevision, Active.Filter);
        if (draft.OneShot) draft.Prepared = prepared;
        else LaunchCommand(draft, prepared);
    }

    private static int VisibleCommandMarks(ListingModel listing) => listing.Filter is null ? listing.MarkedCount :
        listing.MarkedCount - listing.GetMarkStats().HiddenByFilter;

    private IReadOnlyList<string> VisibleCommandNames()
    {
        int marks = VisibleCommandMarks(Active);
        if (marks == 0) return [];
        if (marks > TerminalHandoff.CommandLineLimit / 2)
            throw Fault.New<InvalidDataException>(SessionMsg.TooManyItemsMarkedCommandNarrowText);
        var selection = Active.GetSelection(includeHiddenMarks: false);
        using var releaseSelection = selection as IDisposable;
        return selection.Select(item => item.Name).ToArray();
    }

    private void LaunchCommand(CommandDraft draft, PreparedCommand prepared)
    {
        if (!CanHandOff(out var refusal)) { draft.Problem = refusal; return; }
        if (!CommandLocationMatches(draft) || !prepared.Matches(Active))
        {
            draft.Prepared = null;
            draft.Problem = SessionMsg.SelectionChangedReviewItAgainBeforeText;
            return;
        }
        draft.Running = true;
        _handoff = draft.Handoff = TerminalHandoff.Command(prepared.Expanded, draft.Folder, draft.Waits && _commandSettings.WaitAfterCommand,
            () => !CommandLocationMatches(draft) || !prepared.Matches(Active) ? SessionMsg.SelectionChangedBeforeLaunchText :
                CommandFolderBinding(draft.Folder) is var binding && binding.Identity != draft.FolderIdentity
                    ? binding.Problem ?? SessionMsg.CommandFolderReplacedBeforeLaunchText : null);
        HandoffRequested?.Invoke();
    }

    private bool FinishCommand(TerminalHandoff handoff, LocalizedText? failure)
    {
        if (_lineRun is { } line && ReferenceEquals(line.Handoff, handoff)) return FinishLineCommand(line, failure);
        if (!handoff.IsCommand || _command is not { } draft) return false;
        if (failure is null)
        {
            if (_commandLineOpen) RememberCommand(draft.Input.Save());
            _command = null;
            Become(Page.CommandLine, Page.Panels);
            return false;
        }
        draft.Running = false;
        draft.Prepared = null;
        draft.Problem = failure;
        return true;
    }

    private bool TryReviewOpener()
    {
        if (!_commandSettings.EnterToOpen || !CanAccept || CommandFolder() is not { } folder ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File || entry.Has(EntryFlags.Link | EntryFlags.Unavailable))
            return false;
        if (!CanHandOff(out var refusal)) { _status = refusal; return true; }
        var review = new OpenerReview(Active, folder, entry.Name, Active.FocusedStoreIndex);
        _opener = review;
        _page = Page.OpenerReview;
        CheckOffLoop(review.Path, () => BindOpener(review), () => ReferenceEquals(_opener, review) && IsLive(Page.OpenerReview),
            result => { (review.Binding, review.Problem) = result; review.Checking = false; },
            late: problem => { review.Problem = problem.Shown; review.Checking = false; },
            dropped: () => { review.Problem = SessionMsg.OpenerCheckSupersededOpenFileAgainText; review.Checking = false; });
        return true;
    }

    private (OpenerBinding? Binding, LocalizedText? Problem) BindOpener(OpenerReview review)
    {
        var settings = TerminalCommandSettings.Read(_commandSettingsPath, out LocalizedText? problem);
        if (problem is not null) return (null, problem);
        if (settings.Match(review.Name, out problem) is not { } rule) return (null, problem ?? SessionMsg.EnterToOpenOffText);
        string? executablePath = OperatingSystem.IsWindows() ? rule.Program : UnixFiles.RealPath(rule.Program);
        if (executablePath is null) return (null, SessionMsg.ConfiguredOpenerUnavailableText);
        if (TerminalHandoff.Trusted(executablePath, out problem) is not { } program) return (null, problem);
        var folder = CommandFolderBinding(review.Folder);
        if (folder.Identity is null) return (null, folder.Problem);
        if (!TerminalLocalFacts.IsOrdinaryFile(review.Path) || _commandFiles.GetFileIdentity(review.Path) is not { } item ||
            _commandFiles.GetFileIdentity(program) is not { } executable)
            return (null, SessionMsg.OpenerFileCouldNotIdentifiedAsText);
        return (new(program, executable, item, folder.Identity, [.. rule.Arguments, review.Path]), null);
    }

    private bool OpenerSelectionMatches(OpenerReview review) => ReferenceEquals(Active, review.Listing) &&
        ReferenceEquals(Active.Store, review.Store) && Active.FocusedStoreIndex == review.Focused &&
        string.Equals(FocusedCommandName(), review.Name, StringComparison.Ordinal) &&
        string.Equals(CommandFolder(), review.Folder, StringComparison.Ordinal);

    private void OpenerReviewKey(KeyChord key)
    {
        if (_opener is not { } review || key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape": _opener = null; _page = Page.Panels; return;
            case "Home": review.Offset = 0; return;
            case "Left": review.Offset = Math.Max(0, review.Offset - 16); return;
            case "Right": review.Offset += 16; return;
        }
        if (key.Key != "O" || review.Checking || review.Binding is not { } binding) return;
        if (!CanHandOff(out var refusal)) { review.Problem = refusal; return; }
        review.Checking = true;
        _handoff = new TerminalHandoff(binding.Program, binding.Arguments, review.Folder,
            EntryMsg.ConsoleLineText(SessionMsg.OpeningFileText(TerminalEvidence.Path(review.Path))), null, null)
        {
            ValidateLaunch = () => !OpenerSelectionMatches(review) ? SessionMsg.FocusedItemChangedReviewItAgainText :
                BindOpener(review) is var latest && (latest.Binding is not { } current || !binding.Matches(current))
                    ? latest.Problem ?? SessionMsg.OpenerRuleProgramFileChangedReviewText : null,
            Completed = (exit, _, failure) =>
            {
                review.Checking = false;
                if (failure is not null) { review.Problem = failure; review.Binding = null; return; }
                _opener = null;
                Become(Page.OpenerReview, Page.Panels);
                _status = exit == 0 ? SessionMsg.BackFromOpenerText : SessionMsg.OpenerExitedWithCodeText(exit);
                foreach (var listing in _panels)
                    if (listing.State is ListingState.Complete or ListingState.Failed) listing.Refresh();
            },
        };
        HandoffRequested?.Invoke();
    }

    private void DrawCommandLine(TerminalFrame frame)
    {
        DrawPanels(frame);
        if (_command is not { } draft) return;
        // How many marks a placeholder takes in, then the end of the folder's path in what is left of the row.
        var marked = SessionMsg.VisibleMarkedPrefixText(VisibleCommandMarks(draft.Listing));
        int folderAt = TerminalText.Width(marked) + 3, room = Math.Max(0, _width - folderAt);
        frame.Put(_height - 3, 0, TerminalText.Row(new(marked, folderAt - 3), new(" | ", 3),
            new(TerminalText.TailCell(TerminalText.PathEvidence(draft.Folder), room), room)), tone: FrameTone.Mark);
        if (draft.Prepared is { } prepared)
            frame.Put(_height - 2, 0, TerminalText.PadCell(TerminalText.Cell(TerminalText.FieldEvidence(prepared.Expanded, literalBackslash: true), _width), _width), tone: FrameTone.Target);
        else PutField(frame, _height - 2, draft.OneShot ? "! " : "; ", field: draft.Input.Field);
        LocalizedText keys = draft.ProblemShown is { } problem ? problem : draft.Checking ? SessionMsg.CheckingCommandFolderText :
            draft.Prepared is not null ? SessionMsg.RunReviewedCommandKeysText() : draft.OneShot ? SessionMsg.ReviewCommandKeysText() :
            SessionMsg.RunCommandKeysText();
        frame.Put(_height - 1, 0, keys, tone: draft.Problem is null ? FrameTone.Default : FrameTone.Warning);
    }

    private void DrawOpenerReview(TerminalFrame frame)
    {
        DrawPanels(frame);
        if (_opener is not { } review) return;
        var text = review.Checking ? SessionMsg.CheckingOpenerText : review.Problem is { } issue
            ? TerminalText.Evidence(issue) : review.Binding is { } binding
                ? SessionMsg.OpenWithInFolderText(TerminalEvidence.Path(review.Path),
                    TerminalEvidence.Path(binding.Program), TerminalEvidence.Path(review.Folder))
                : SessionMsg.OpenerUnavailableText;
        var (line, offset) = TerminalText.ScrolledLine(text, review.Offset, _width);
        review.Offset = offset;
        frame.Put(_height - 2, 0, line, tone: FrameTone.Target);
        LocalizedText keys = review.Binding is not null ? SessionMsg.OpenReviewedFileKeysText() : SessionMsg.OpenerProblemKeysText();
        frame.Put(_height - 1, 0, keys);
    }
}
