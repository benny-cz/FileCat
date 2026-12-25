using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;

namespace FileCat.Terminal;

/// <summary>
/// Prompt history and completion (M-36). One-line prompts recall their earlier entries with Up and Down; the Find form,
/// whose arrows move between its fields, recalls with Ctrl+P and Ctrl+N. Location and the copy and move destination
/// complete local paths and open provider locations with Tab and Shift+Tab, and list the candidates when there are several.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private enum PromptOutcome { Unhandled, Handled, Changed }

    /// <summary>What Tab completes in a prompt: nothing, folders (Location) or any path (a destination).</summary>
    private enum Completes { Nothing, Folders, Paths }

    /// <summary>An Up/Down walk through one prompt's history, from the text typed before it.</summary>
    private sealed class Recall(TerminalTextField field, string prompt, string draft)
    {
        internal TerminalTextField Field { get; } = field;
        internal string Prompt { get; } = prompt;
        internal string Draft { get; } = draft;
        /// <summary>Entries back from the newest; -1 is the text typed before.</summary>
        internal int Index = -1;
        internal string Shown = draft;
    }

    /// <summary>One Tab completion: the candidates for the text it was asked for, and the one Tab put in the field.</summary>
    private sealed class Completion(PageEntry entry, TerminalTextField field, string typed, string head, Action? changed)
    {
        /// <summary>The prompt's own entry and page, so a result that lands while Help covers the prompt still applies.</summary>
        internal PageEntry Entry { get; } = entry;
        internal Page Page { get; } = entry.Page;
        internal TerminalTextField Field { get; } = field;
        /// <summary>The text when Tab was pressed: a result for another text is dropped.</summary>
        internal string Typed { get; } = typed;
        /// <summary>The text before the name being completed: a folder and its separator, or nothing.</summary>
        internal string Head { get; } = head;
        /// <summary>Runs when the text changes after Tab, so a review prepares the new destination.</summary>
        internal Action? Changed { get; } = changed;
        /// <summary>The whole text each candidate puts in the field.</summary>
        internal List<string> Candidates = [];
        internal bool Listing = true, Truncated;
        internal int Index = -1;
        internal string Shown = typed;
        internal LocalizedText? Note;
    }

    private Recall? _recall;
    private Completion? _completion;

    /// <summary>
    /// The history and completion keys of the one-line prompt shown: Up and Down recall the prompt's entries, Tab and
    /// Shift+Tab complete what <paramref name="completes"/> allows. <paramref name="changed"/> runs when a completion changes
    /// the text after this key returns.
    /// </summary>
    private PromptOutcome PromptKey(string prompt, KeyChord key, Completes completes = Completes.Nothing, Action? changed = null)
    {
        if (key == new KeyChord("Up", KeyMods.None) || key == new KeyChord("Down", KeyMods.None))
            return RecallEntry(prompt, _field, older: key.Key == "Up");
        if (completes != Completes.Nothing && (key == new KeyChord("Tab", KeyMods.None) || key == new KeyChord("Tab", KeyMods.Shift)))
            return Complete(_field, completes, backward: key.Mods == KeyMods.Shift, changed) ? PromptOutcome.Changed : PromptOutcome.Handled;
        return PromptOutcome.Unhandled;
    }

    /// <summary>
    /// The prompt's previous (older) or next entry in the field. Entries equal to the text shown are passed over, so each
    /// press changes it; past the newest entry the text typed before comes back.
    /// </summary>
    private PromptOutcome RecallEntry(string prompt, TerminalTextField field, bool older)
    {
        var entries = _history.Entries(prompt);
        if (_recall is not { } recall || !ReferenceEquals(recall.Field, field) || recall.Prompt != prompt || recall.Shown != field.Text)
            recall = _recall = new Recall(field, prompt, field.Text);
        for (int index = recall.Index + (older ? 1 : -1); index >= -1 && index < entries.Count; index += older ? 1 : -1)
        {
            string candidate = index < 0 ? recall.Draft : entries[entries.Count - 1 - index];
            if (index >= 0 && candidate == field.Text) continue;
            recall.Index = index;
            field.Set(candidate, field.Limit);
            recall.Shown = field.Text;
            _completion = null;
            return PromptOutcome.Changed;
        }
        return PromptOutcome.Handled;
    }

    /// <summary>
    /// Tab in a path prompt. Again on the text a completion put there, it steps through the candidates (Shift+Tab back).
    /// Otherwise it lists the folder named before the last separator, off the terminal loop: one match completes (a folder
    /// with its separator), several complete their common start and are listed. Text with "://" completes from the provider
    /// locations open in the tabs and the locations entered before. True when the text changed now.
    /// </summary>
    private bool Complete(TerminalTextField field, Completes completes, bool backward, Action? changed)
    {
        if (_completion is { Listing: false, Candidates.Count: > 1 } open && ReferenceEquals(open.Field, field) && open.Shown == field.Text)
        {
            int count = open.Candidates.Count;
            open.Index = open.Index < 0 ? (backward ? count - 1 : 0) : (open.Index + (backward ? count - 1 : 1)) % count;
            field.Set(open.Candidates[open.Index], field.Limit);
            open.Shown = field.Text;
            _recall = null;
            return true;
        }
        if (_completion is { Listing: true } waiting && ReferenceEquals(waiting.Field, field) && waiting.Typed == field.Text) return false;
        string text = field.Text;
        if (text.Contains("://", StringComparison.Ordinal))
        {
            var known = _tabs.SelectMany(tabs => tabs).Select(tab => tab.Listing)
                .Where(listing => listing.Location is { IsFileSystem: false }).Select(DisplayPath)
                .Concat(_history.Entries(TerminalPromptHistory.Location).Where(entry => entry.Contains("://", StringComparison.Ordinal)));
            var remote = _completion = new Completion(_entries[^1], field, text, "", changed);
            FinishCompletion(remote, known.Where(candidate => candidate.Length > text.Length &&
                candidate.StartsWith(text, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToList(), truncated: false, problem: null);
            return field.Text != text;
        }
        int separator = text.LastIndexOfAny(OperatingSystem.IsWindows() ? ['/', '\\'] : ['/']);
        string head = text[..(separator + 1)], prefix = text[(separator + 1)..];
        var completion = _completion = new Completion(_entries[^1], field, text, head, changed);
        if (CompletionFolder(head) is not { } folder)
        {
            completion.Listing = false;
            completion.Note = SessionMsg.TabCompletesAbsolutePathNameActiveText;
            return false;
        }
        char mark = separator >= 0 ? text[separator] : Path.DirectorySeparatorChar;
        bool foldersOnly = completes == Completes.Folders;
        _ = Task.Factory.StartNew(() =>
        {
            List<string> names = [];
            bool truncated = false;
            LocalizedText? problem = null;
            try { (names, truncated) = CompletionNames(folder, prefix, foldersOnly, mark); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
            { problem = ErrorText.ForPeople(ex); }
            _owner.TryPost(() => FinishCompletion(completion, names.Select(name => head + name).ToList(), truncated, problem));
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return false;
    }

    /// <summary>The local folder a typed folder part names: ~ is home, and a relative part starts at the active panel's folder.</summary>
    private string? CompletionFolder(string head)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string folder = head;
        if (home.Length > 0 && (folder == "~/" || OperatingSystem.IsWindows() && folder == "~\\"))
            folder = home + Path.DirectorySeparatorChar;
        else if (home.Length > 0 && (folder.StartsWith("~/", StringComparison.Ordinal) ||
            OperatingSystem.IsWindows() && folder.StartsWith("~\\", StringComparison.Ordinal)))
            folder = Path.Join(home, folder[2..]);
        if (folder.Length > 0 && Path.IsPathFullyQualified(folder)) return folder;
        return Active.Location is { IsFileSystem: true } here ? Path.GetFullPath(folder.Length == 0 ? "." : folder, here.Path) : null;
    }

    /// <summary>
    /// The names in <paramref name="folder"/> that start with <paramref name="prefix"/> (case as the platform's file systems
    /// usually compare), folders with their separator; dot names only when the prefix starts with a dot. Links are named but
    /// never completed into. At most 1,000 matches from the first 100,000 names.
    /// </summary>
    private static (List<string> Names, bool Truncated) CompletionNames(string folder, string prefix, bool foldersOnly, char mark)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        var names = new List<string>();
        bool truncated = false;
        int scanned = 0;
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            if (++scanned > 100_000 || names.Count >= 1000) { truncated = true; break; }
            string name = entry.Name;
            if (!name.StartsWith(prefix, comparison) || name.StartsWith('.') && !prefix.StartsWith('.')) continue;
            bool link = entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
            bool isFolder = entry is DirectoryInfo && !link;
            if (foldersOnly && !isFolder) continue;
            names.Add(isFolder ? name + mark : name);
        }
        names.Sort(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        return (names, truncated);
    }

    /// <summary>
    /// A completion's candidates arrived: applied while its prompt is still open, shown or under Help (H-07), and its field
    /// still holds the text Tab was pressed on. Otherwise the result is dropped and the next Tab asks again.
    /// </summary>
    private void FinishCompletion(Completion completion, List<string> candidates, bool truncated, LocalizedText? problem)
    {
        if (_disposed || !ReferenceEquals(_completion, completion)) return;
        if (!_entries.Contains(completion.Entry) || completion.Entry.Page != completion.Page ||
            !ReferenceEquals(completion.Entry.Field, completion.Field) || completion.Field.Text != completion.Typed)
        {
            _completion = null;
            return;
        }
        completion.Listing = false;
        completion.Truncated = truncated;
        if (problem is not null) { completion.Note = SessionMsg.CannotCompletePathText(TerminalText.Evidence(problem)); Changed?.Invoke(); return; }
        completion.Candidates = candidates;
        if (candidates.Count == 0) { completion.Note = SessionMsg.NothingHereStartsWithThatText; Changed?.Invoke(); return; }
        string common = candidates.Count == 1 ? candidates[0] : CommonStart(candidates);
        if (common.Length > completion.Typed.Length)
        {
            completion.Field.Set(common, completion.Field.Limit);
            completion.Shown = completion.Field.Text;
            _recall = null;
            completion.Changed?.Invoke();
        }
        // One match is done: the next Tab completes inside it.
        if (candidates.Count == 1) _completion = null;
        Changed?.Invoke();
    }

    private static string CommonStart(List<string> texts)
    {
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string first = texts[0];
        int length = first.Length;
        foreach (string text in texts.Skip(1))
        {
            length = Math.Min(length, text.Length);
            while (length > 0 && !string.Equals(first[..length], text[..length], comparison)) length--;
        }
        // Never end inside a surrogate pair.
        if (length > 0 && char.IsHighSurrogate(first[length - 1])) length--;
        return first[..length];
    }

    /// <summary>
    /// The completion of the field shown, in rows <paramref name="top"/> to <paramref name="bottom"/>: a note, or the
    /// candidates with the chosen one in reverse video, below a row that counts them.
    /// </summary>
    private void DrawCompletion(TerminalFrame frame, int top, int bottom)
    {
        if (_completion is not { } completion || !ReferenceEquals(completion.Field, _field) ||
            _field.Text != completion.Shown && _field.Text != completion.Typed || bottom < top)
            return;
        if (completion.Listing || completion.Note is not null)
        {
            frame.Put(bottom, 0, TerminalText.Row(new TerminalCell(completion.Listing ? SessionMsg.CompletingText : completion.Note!, _width)),
                tone: FrameTone.Muted);
            return;
        }
        int count = completion.Candidates.Count;
        if (count < 2) return;
        int rows = Math.Min(count, bottom - top);
        if (rows < 1) return;
        int first = Math.Clamp(completion.Index - rows / 2, 0, count - rows);
        int row = bottom - rows;
        var where = (completion.Index < 0, completion.Truncated) switch
        {
            (true, false) => SessionMsg.CompletionMatchesText(count),
            (true, true) => SessionMsg.FirstCompletionMatchesText(count),
            (false, false) => SessionMsg.CompletionMatchOfText(completion.Index + 1, count),
            (false, true) => SessionMsg.FirstCompletionMatchOfText(completion.Index + 1, count),
        };
        frame.Put(row++, 0, TerminalText.Row(new TerminalCell(Fmt.Gap(where, SessionMsg.CompletionKeysText()), _width)), tone: FrameTone.Accent);
        for (int i = first; i < first + rows; i++)
        {
            string candidate = completion.Candidates[i];
            string name = candidate[completion.Head.Length..];
            string shown = completion.Head.Length == 0 ? TerminalText.FieldEvidence(name) : CandidateEvidence(name);
            frame.Put(row++, 0, TerminalText.PadCell(TerminalText.Cell("  " + shown, _width), _width), i == completion.Index,
                tone: FrameTone.Target);
        }
    }

    /// <summary>A local candidate's name as names show, with the separator a folder ends with.</summary>
    private static string CandidateEvidence(string name)
    {
        bool folder = name.Length > 1 && (name[^1] == '/' || OperatingSystem.IsWindows() && name[^1] == '\\');
        return folder ? TerminalText.BareNameEvidence(name[..^1], TerminalText.LocalPathStyle) + name[^1]
            : TerminalText.BareNameEvidence(name, TerminalText.LocalPathStyle);
    }
}
