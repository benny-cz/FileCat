using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Resources;
using FileCat.Core.Threading;

namespace FileCat.Terminal;

/// <summary>
/// I-07: the hotlist of bookmarked local folders (' as ranger's jump key, or the shared Bookmarks command where its chord
/// arrives) and the hidden-files toggle (Alt+. as in mc, or the shared command where the kitty keyboard protocol delivers
/// Ctrl+. or Ctrl+H). Both are in the Actions menu, their plain route.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private TerminalBookmarks? _bookmarks;
    private int _hotlistIndex;
    // Evidence already (H-17): every outside part is escaped where the message is made, and it is drawn as it is.
    private string? _hotlistMessage;
    // The folder check in flight, and its folder: a later check, or the hotlist closing, drops an earlier one's answer.
    private int _hotlistCheck;
    private string? _hotlistChecking;
    /// <summary>A check's answer that came while an overlay covered the hotlist (Help, Operations, a server question): it
    /// is applied when the hotlist shows again, never dropped with "Checking" left on screen (review round 2, #4).</summary>
    private Action? _hotlistAnswer;
    // Hidden files and folders are shown, as the listing's default; Alt+. hides them in every panel and tab.
    private bool _showHidden = true;

    /// <summary>The hotlist, read when first opened; its file sits beside the prompt history, in the settings folder.</summary>
    private TerminalBookmarks Bookmarks => _bookmarks ??= new TerminalBookmarks(
        _paths.PromptHistoryPath is { } history && Path.GetDirectoryName(history) is { Length: > 0 } settings
            ? Path.Join(settings, TerminalBookmarks.FileName) : null);

    private void ToggleHidden()
    {
        _showHidden = !_showHidden;
        foreach (var listing in _panels.Concat(AllTabs.Select(tab => tab.Listing)).Distinct()) listing.ShowHidden = _showHidden;
        _status = _showHidden ? "Hidden files and folders are shown; Alt+. hides them."
            : "Hidden files and folders are not shown; Alt+. shows them.";
    }

    private void OpenHotlist()
    {
        _hotlistIndex = 0;
        _hotlistCheck++;
        _hotlistChecking = null;
        _hotlistAnswer = null;
        _hotlistMessage = Bookmarks.Persists ? null : "This hotlist is kept for this session only.";
        PushOverlay(Page.Hotlist);
    }

    private void HotlistKey(KeyChord key)
    {
        var folders = Bookmarks.Folders;
        _hotlistMessage = null;
        int page = Math.Max(1, _height - 7);
        // 1 to 9 go to that bookmark at once.
        if (key.Mods == KeyMods.None && key.Key is { Length: 2 } digit && digit[0] == 'D' && digit[1] is >= '1' and <= '9')
        {
            GoToBookmark(digit[1] - '1');
            return;
        }
        if (key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape":
                _hotlistCheck++;
                _hotlistChecking = null;
                _hotlistAnswer = null;
                PopEntry();
                return;
            case "Up": _hotlistIndex = Math.Max(0, _hotlistIndex - 1); return;
            case "Down": _hotlistIndex = Math.Min(Math.Max(0, folders.Count - 1), _hotlistIndex + 1); return;
            case "PageUp": _hotlistIndex = Math.Max(0, _hotlistIndex - page); return;
            case "PageDown": _hotlistIndex = Math.Min(Math.Max(0, folders.Count - 1), _hotlistIndex + page); return;
            case "Home": _hotlistIndex = 0; return;
            case "End": _hotlistIndex = Math.Max(0, folders.Count - 1); return;
            case "Enter": GoToBookmark(_hotlistIndex); return;
            case "A":
                if (Active.Location is not { IsFileSystem: true } here)
                { _hotlistMessage = "Only an ordinary local folder can be bookmarked."; return; }
                string added = here.Path;
                CheckHotlistFolder(added, (refusal, ordinary) =>
                {
                    if (!ordinary) { _hotlistMessage = "Only an ordinary local folder can be bookmarked."; return; }
                    _hotlistMessage = Bookmarks.Add(added) ?? "Added " + TerminalText.PathEvidence(added) + ".";
                    _hotlistIndex = Math.Max(0, Bookmarks.Folders.Count - 1);
                }, refuse: false);
                return;
            case "D" or "Delete" when folders.Count > 0:
                string removed = folders[Math.Clamp(_hotlistIndex, 0, folders.Count - 1)];
                _hotlistMessage = Bookmarks.Remove(removed) ?? "Removed " + TerminalText.PathEvidence(removed) + ".";
                _hotlistIndex = Math.Clamp(_hotlistIndex, 0, Math.Max(0, Bookmarks.Folders.Count - 1));
                return;
        }
    }

    /// <summary>Goes to a bookmark in the ACTIVE panel; a folder that is no longer an ordinary local folder is refused.</summary>
    private void GoToBookmark(int index)
    {
        var folders = Bookmarks.Folders;
        if (index < 0 || index >= folders.Count) { _hotlistMessage = $"The hotlist has no folder {index + 1}."; return; }
        string folder = folders[index];
        CheckHotlistFolder(folder, (refusal, ordinary) =>
        {
            if (refusal is not null) { _hotlistMessage = refusal; return; }
            if (!ordinary)
            { _hotlistMessage = "Not an ordinary local folder now: " + TerminalText.PathEvidence(folder) + ". D removes it."; return; }
            PopEntry();
            NavigateActive(Location.FileSystem(folder));
            StatusEvidence("Hotlist: " + TerminalText.PathEvidence(folder));
        }, refuse: true);
    }

    /// <summary>
    /// Whether a hotlist folder may be opened (with <paramref name="refuse"/>, the panels' own refusal) and is an ordinary
    /// local folder, read as a check of its mount's check lane, never on the terminal loop: a bookmark on a mount that stopped
    /// answering cannot freeze the terminal. <paramref name="then"/> runs on the loop while this hotlist is still shown and
    /// no later check replaced this one.
    /// </summary>
    private void CheckHotlistFolder(string folder, Action<string?, bool> then, bool refuse)
    {
        int check = ++_hotlistCheck;
        var paths = _paths;
        _hotlistChecking = folder;
        // On the folder's own check lane, one check at a time, with a deadline (review round 3, M4): a bookmark on a mount that
        // stopped answering says so, where "Checking" stayed for good.
        RunLaneCheck(folder, () => refuse && paths.RefusalShown(folder) is { } refusal ? (refusal, false)
            : ((string?)null, TerminalLocalFacts.IsOrdinaryDirectory(folder)), (answer, problem) =>
        {
            if (_disposed || check != _hotlistCheck || !IsLive(Page.Hotlist)) return;
            void Apply()
            {
                _hotlistChecking = null;
                _hotlistMessage = null;
                if (problem is not null) { _hotlistMessage = problem.Shown; return; }
                then(answer.Item1, answer.Item2);
            }
            if (VisiblePage == Page.Hotlist) Apply();
            else _hotlistAnswer = Apply;
            Changed?.Invoke();
        });
    }

    /// <summary>The hotlist shows again under a closed overlay: an answer that came meanwhile is applied now.</summary>
    private void HotlistShownAgain()
    {
        if (VisiblePage != Page.Hotlist || _hotlistAnswer is not { } answer) return;
        _hotlistAnswer = null;
        answer();
    }

    private void DrawHotlist(TerminalFrame frame)
    {
        var folders = Bookmarks.Folders;
        frame.Put(0, 0, $"=^.^=  HOTLIST  {Many(folders.Count, "folder")}", true, tone: FrameTone.Accent);
        frame.Put(1, 0, FitKeys(_width, "Bookmarked local folders. Enter or 1-9 goes there in the ACTIVE panel.",
            "Enter or 1-9 goes there in the ACTIVE panel."), limit: _width, tone: FrameTone.Muted);
        frame.PutRule(2, 0, Math.Max(1, _width - 1));
        int rows = Math.Max(1, _height - 6);
        _hotlistIndex = Math.Clamp(_hotlistIndex, 0, Math.Max(0, folders.Count - 1));
        if (folders.Count == 0)
            frame.Put(3, 0, "No bookmarks yet. A adds the ACTIVE panel's folder.", limit: _width, tone: FrameTone.Muted);
        int top = Math.Clamp(_hotlistIndex - rows / 2, 0, Math.Max(0, folders.Count - rows));
        for (int i = 0; i < rows && top + i < folders.Count; i++)
        {
            int index = top + i;
            bool selected = index == _hotlistIndex;
            // A click chooses the folder; a double click goes there, as Enter does (L-66).
            ClickRow(3 + i, () => _hotlistIndex = index, () => DispatchPageKey(new KeyChord("Enter", KeyMods.None), null));
            string number = index < 9 ? (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : " ";
            string lead = (selected ? "> " : "  ") + number + "  ";
            string line = lead + TerminalText.TailCell(TerminalText.BarePathEvidence(folders[index]), Math.Max(4, _width - lead.Length));
            if (selected) frame.Focus = (0, 3 + i); // Where screen readers follow the focus (M-65).
            frame.Put(3 + i, 0, selected ? TerminalText.PadCell(line, _width) : line, selected, _width,
                role: selected ? null : TerminalRole.Path);
        }
        if (_hotlistMessage is { } message) frame.Put(_height - 2, 0, message, limit: _width, tone: FrameTone.Muted);
        else if (_hotlistChecking is { } checking)
            frame.Put(_height - 2, 0, "Checking " + TerminalText.PathEvidence(checking) + "…", limit: _width, tone: FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            "Enter Go  1-9 Go  A Add this folder  D Remove  Esc Back",
            "Enter Go  A Add  D Remove  Esc Back"), tone: FrameTone.Accent);
    }
}
