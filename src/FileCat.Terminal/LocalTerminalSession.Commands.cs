using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.Selection;

namespace FileCat.Terminal;

internal sealed partial class LocalTerminalSession
{
    private const string CommandFolderRequired = "Open an ordinary local folder before running a command.";
    private readonly IFileSystemOperations _commandFiles;
    private readonly string? _commandSettingsPath;
    private readonly TerminalCommandSettings _commandSettings;
    private CommandDraft? _command;
    private OpenerReview? _opener;

    private sealed class CommandDraft(ListingModel listing, string folder, bool oneShot)
    {
        internal ListingModel Listing { get; } = listing;
        internal string Folder { get; } = folder;
        internal bool OneShot { get; } = oneShot;
        internal TerminalCommandLine Input { get; } = new();
        internal bool Checking { get; set; } = true;
        internal bool Running { get; set; }
        internal string? FolderIdentity { get; set; }
        internal string? Problem { get; set; }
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
        internal string? Problem { get; set; }
        internal int Offset { get; set; }
    }

    private string? CommandFolder() => Active.Location is { IsFileSystem: true } location && !InArchive(Active)
        ? location.Path : null;

    private (string? Identity, string? Problem) CommandFolderBinding(string folder)
    {
        if (OperatingSystem.IsWindows() && (folder.StartsWith(@"\\", StringComparison.Ordinal) ||
            folder.StartsWith("//", StringComparison.Ordinal)))
            return (null, "System32 cmd.exe needs a local drive path without a UNC or extended-path prefix.");
        if (_paths.Refusal(folder) is { } refusal) return (null, refusal);
        if (!TerminalLocalFacts.IsOrdinaryDirectory(folder) || _commandFiles.GetFileIdentity(folder) is not { } identity)
            return (null, "The command folder is unavailable or cannot be identified.");
        return (identity, null);
    }

    private void OpenCommandLine(bool oneShot = false, bool insertName = false)
    {
        if (!CanHandOff(out string refusal)) { _status = refusal; return; }
        if (CommandFolder() is not { } folder) { _status = CommandFolderRequired; return; }
        var draft = new CommandDraft(Active, folder, oneShot);
        _command = draft;
        _page = Page.CommandLine;
        CheckOffLoop(folder, () => CommandFolderBinding(folder), () => ReferenceEquals(_command, draft) && IsLive(Page.CommandLine),
            answer => { draft.Checking = false; (draft.FolderIdentity, draft.Problem) = answer; },
            late: problem => { draft.Checking = false; draft.Problem = problem.Shown; },
            dropped: () => { draft.Checking = false; draft.Problem = "The folder check was superseded. Open the command again."; });
        if (insertName) InsertCommandName(draft);
    }

    private void InsertCommandName(CommandDraft draft)
    {
        draft.Problem = FocusedCommandName() is { } name ? draft.Input.InsertName(name) :
            "Focus an item other than the parent row to insert its name.";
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
            OpenCommandPalette("COMMAND / ACTIONS", [new("", "Insert focused name", default, () => InsertCommandName(draft))]);
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None)) { PrepareCommand(draft); return; }
        if (draft.Input.Field.Edit(key, text) == TerminalTextField.Result.Changed && draft.FolderIdentity is not null) draft.Problem = null;
    }

    private void PasteCommand(string text)
    {
        if (_command is not { Prepared: null, Running: false } draft) return;
        draft.Problem = text.TrimEnd('\r', '\n').Any(char.IsControl) ? "Paste a single command without control characters." :
            draft.Input.Field.PasteLine(text);
    }

    private bool CommandLocationMatches(CommandDraft draft) => ReferenceEquals(Active, draft.Listing) &&
        string.Equals(CommandFolder(), draft.Folder, StringComparison.Ordinal);

    private void PrepareCommand(CommandDraft draft)
    {
        if (draft.Checking) return;
        if (draft.FolderIdentity is null) { draft.Problem ??= CommandFolderRequired; return; }
        if (!CommandLocationMatches(draft) || Active.State != ListingState.Complete || Active.IsRefreshing)
        { draft.Problem = "The active listing changed or is refreshing. Review the current selection before running."; return; }
        if (string.IsNullOrWhiteSpace(draft.Input.Field.Text)) { draft.Problem = "Type a command first."; return; }
        (string expanded, string? problem) expansion;
        try { expansion = draft.Input.Expand(FocusedCommandName(), VisibleCommandNames); }
        catch (InvalidDataException unavailable) { draft.Problem = unavailable.Message; return; }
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
            throw new InvalidDataException("Too many items are marked for a command. Narrow the visible selection.");
        var selection = Active.GetSelection(includeHiddenMarks: false);
        using var releaseSelection = selection as IDisposable;
        return selection.Select(item => item.Name).ToArray();
    }

    private void LaunchCommand(CommandDraft draft, PreparedCommand prepared)
    {
        if (!CanHandOff(out string refusal)) { draft.Problem = refusal; return; }
        if (!CommandLocationMatches(draft) || !prepared.Matches(Active))
        {
            draft.Prepared = null;
            draft.Problem = "The selection changed. Review it again before running.";
            return;
        }
        draft.Running = true;
        _handoff = TerminalHandoff.Command(prepared.Expanded, draft.Folder, draft.OneShot && _commandSettings.WaitAfterCommand,
            () => !CommandLocationMatches(draft) || !prepared.Matches(Active) ? "The selection changed before launch." :
                CommandFolderBinding(draft.Folder) is var binding && binding.Identity != draft.FolderIdentity
                    ? binding.Problem ?? "The command folder was replaced before launch." : null);
        HandoffRequested?.Invoke();
    }

    private bool FinishCommand(TerminalHandoff handoff, string? failure)
    {
        if (!handoff.IsCommand || _command is not { } draft) return false;
        if (failure is null)
        {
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
        if (!CanHandOff(out string refusal)) { _status = refusal; return true; }
        var review = new OpenerReview(Active, folder, entry.Name, Active.FocusedStoreIndex);
        _opener = review;
        _page = Page.OpenerReview;
        CheckOffLoop(review.Path, () => BindOpener(review), () => ReferenceEquals(_opener, review) && IsLive(Page.OpenerReview),
            result => { (review.Binding, review.Problem) = result; review.Checking = false; },
            late: problem => { review.Problem = problem.Shown; review.Checking = false; },
            dropped: () => { review.Problem = "The opener check was superseded. Open the file again."; review.Checking = false; });
        return true;
    }

    private (OpenerBinding? Binding, string? Problem) BindOpener(OpenerReview review)
    {
        var settings = TerminalCommandSettings.Read(_commandSettingsPath, out string? problem);
        if (problem is not null) return (null, problem);
        if (settings.Match(review.Name, out problem) is not { } rule) return (null, problem ?? "Enter-to-open is off.");
        string? executablePath = OperatingSystem.IsWindows() ? rule.Program : UnixFiles.RealPath(rule.Program);
        if (executablePath is null) return (null, "The configured opener is unavailable.");
        if (TerminalHandoff.Trusted(executablePath, out problem) is not { } program) return (null, problem);
        var folder = CommandFolderBinding(review.Folder);
        if (folder.Identity is null) return (null, folder.Problem);
        if (!TerminalLocalFacts.IsOrdinaryFile(review.Path) || _commandFiles.GetFileIdentity(review.Path) is not { } item ||
            _commandFiles.GetFileIdentity(program) is not { } executable)
            return (null, "The opener or file could not be identified as an ordinary file.");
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
        if (!CanHandOff(out string refusal)) { review.Problem = refusal; return; }
        review.Checking = true;
        _handoff = new TerminalHandoff(binding.Program, binding.Arguments, review.Folder, "filecat-tui: opening " +
            TerminalText.PathEvidence(review.Path), null, null)
        {
            ValidateLaunch = () => !OpenerSelectionMatches(review) ? "The focused item changed. Review it again." :
                BindOpener(review) is var latest && (latest.Binding is not { } current || !binding.Matches(current))
                    ? latest.Problem ?? "The opener rule, program or file changed. Review it again." : null,
            Completed = (exit, _, failure) =>
            {
                review.Checking = false;
                if (failure is not null) { review.Problem = failure; review.Binding = null; return; }
                _opener = null;
                Become(Page.OpenerReview, Page.Panels);
                _status = exit == 0 ? "Back from the opener." : $"The opener exited with code {exit}.";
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
        string folder = TerminalText.PathEvidence(draft.Folder);
        string prefix = $"{VisibleCommandMarks(draft.Listing)} visible marked | ";
        string summary = prefix + TerminalText.TailCell(folder, Math.Max(0, _width - prefix.Length));
        frame.Put(_height - 3, 0, TerminalText.PadCell(summary, _width), tone: FrameTone.Mark);
        if (draft.Prepared is { } prepared)
            frame.Put(_height - 2, 0, TerminalText.PadCell(TerminalText.Cell(TerminalText.FieldEvidence(prepared.Expanded, literalBackslash: true), _width), _width), tone: FrameTone.Target);
        else PutField(frame, _height - 2, draft.OneShot ? "! " : "; ", field: draft.Input.Field);
        string keys = draft.Problem is { } problem ? TerminalText.Evidence(problem) : draft.Checking ? "Checking the command folder…" :
            draft.Prepared is not null ? "R Run reviewed command  Esc Edit" : draft.OneShot ? "Enter Review  F2 Actions  Esc Panels" :
            "Enter Run  F2 Actions  Esc Panels";
        frame.Put(_height - 1, 0, TerminalText.PadCell(TerminalText.Cell(keys, _width), _width), tone: draft.Problem is null ? FrameTone.Default : FrameTone.Warning);
    }

    private void DrawOpenerReview(TerminalFrame frame)
    {
        DrawPanels(frame);
        if (_opener is not { } review) return;
        string text = review.Checking ? "Checking opener, file and folder…" : review.Problem is { } issue ?
            TerminalText.Evidence(issue) : review.Binding is { } binding ? "Open " + TerminalText.PathEvidence(review.Path) +
                " with " + TerminalText.PathEvidence(binding.Program) + " in " + TerminalText.PathEvidence(review.Folder) : "Opener unavailable.";
        review.Offset = Math.Min(review.Offset, Math.Max(0, text.Length - 1));
        frame.Put(_height - 2, 0, TerminalText.PadCell(TerminalText.Cell(text[review.Offset..], _width), _width), tone: FrameTone.Target);
        string keys = review.Binding is not null ? "O Open reviewed file  Left/Right Read  Esc Cancel" : "Left/Right Read  Esc Cancel";
        frame.Put(_height - 1, 0, TerminalText.PadCell(keys, _width));
    }
}
