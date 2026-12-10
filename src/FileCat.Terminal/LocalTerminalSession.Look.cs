using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// The terminal's look as the session shows it (M-39, M-40): the color depth and theme in Key capture, the theme picker
/// (the Actions menu's "Theme…" or T in Help), and the file-type role and LS_COLORS entry of each listed name (M-37).
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private int _themeIndex;
    private ThemeChoice? _themeBefore;
    private string? _themeMessage;

    /// <summary>The LS_COLORS a test renders names with, instead of the process's look (tests compose with their own looks).</summary>
    internal LsColors? LsColorsForTests { get; set; }

    /// <summary>Key capture's lines about the look: the depth and the step that decided it, then the theme and its notes.</summary>
    private IEnumerable<string> LookLines()
    {
        var look = TerminalLook.Current;
        yield return look.Inputs.Depth.Describe();
        string kind = look.Kind switch
        {
            LookKind.Painted => "painted",
            LookKind.Monochrome => "monochrome",
            _ => look.Light ? "ANSI light table" : "ANSI dark table",
        };
        var notes = look.Notes.Where(note => !note.StartsWith("ANSI ", StringComparison.Ordinal));
        if (TerminalLookHost.ThemeFileProblem is { } problem) notes = notes.Prepend(problem);
        yield return $"Theme: {look.ThemeName} ({look.Inputs.Theme.Source}), {kind}. " + string.Join(" ", notes);
    }

    /// <summary>The picker, from the Actions menu or T in Help: every theme, previewed live as the cursor moves.</summary>
    private void OpenThemePicker()
    {
        _themeBefore = TerminalLookHost.Inputs.Theme;
        string current = _themeBefore.Id;
        _themeIndex = Math.Max(0, TerminalThemes.PickerIds(TerminalLookHost.ThemeFile).ToList().FindIndex(id => id.Equals(current, StringComparison.OrdinalIgnoreCase)));
        _themeMessage = null;
        PushOverlay(Page.ThemePicker);
    }

    private void ThemePickerKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        var ids = TerminalThemes.PickerIds(TerminalLookHost.ThemeFile);
        int count = ids.Count;
        int before = _themeIndex;
        switch (key.Key)
        {
            case "Escape":
                if (_themeBefore is { } original) TerminalLookHost.Restore(original);
                PopEntry();
                return;
            case "Up": _themeIndex = Math.Max(0, _themeIndex - 1); break;
            case "Down": _themeIndex = Math.Min(count - 1, _themeIndex + 1); break;
            case "Home": _themeIndex = 0; break;
            case "End": _themeIndex = count - 1; break;
            case "Enter":
            {
                string id = ids[_themeIndex];
                string? problem = TerminalLookHost.Choose(id);
                string name = TerminalThemes.Ids.Contains(id) ? TerminalThemes.DisplayName(id)
                    : TerminalThemes.Named(id, TerminalLookHost.ThemeFile, TerminalThemes.FileName).DisplayName;
                string decided = TerminalLookHost.Override is { } by ? $" {by} decides the theme now; the saved choice applies once neither is set." : "";
                _status = problem is null ? $"Theme {name} saved to {TerminalThemes.FileName}." + decided
                    : $"Theme {name} applies until FileCat exits: {problem}.";
                if (TerminalLookHost.Override is not null && _themeBefore is { } overridden) TerminalLookHost.Restore(overridden);
                PopEntry();
                return;
            }
            default: return;
        }
        if (_themeIndex != before) TerminalLookHost.Preview(ids[_themeIndex]);
    }

    private void DrawThemePicker(TerminalFrame frame)
    {
        var look = TerminalLook.Current;
        frame.Put(0, 0, "=^.^=  THEME", true, tone: FrameTone.Accent);
        string note = TerminalLookHost.Override is { } by
            ? $"{by} decides the theme now; a theme chosen here is saved and applies once neither is set."
            : look.Depth < TerminalColorDepth.TrueColor && look.Kind != LookKind.Monochrome
                ? $"At {ColorDepthDetection.Name(look.Depth)} colors every theme uses the ANSI table; the preview shows that look."
                : look.Kind == LookKind.Monochrome ? "NO_COLOR is set: every theme shows attributes only."
                : "Up/Down previews a theme on the whole screen; Enter keeps it and saves it.";
        int row = 1;
        foreach (string line in TerminalText.WordWrap(note, Math.Max(1, _width - 1)).Take(2)) frame.Put(row++, 0, line, tone: FrameTone.Muted);
        // Every theme at 80x24, with the description and the preview below; fewer rows scroll the list.
        var ids = TerminalThemes.PickerIds(TerminalLookHost.ThemeFile);
        _themeIndex = Math.Clamp(_themeIndex, 0, ids.Count - 1);
        int listTop = row + 1, listRows = Math.Clamp(_height - listTop - 9, 3, ids.Count);
        int first = Math.Clamp(_themeIndex - listRows / 2, 0, Math.Max(0, ids.Count - listRows));
        for (int i = first; i < Math.Min(ids.Count, first + listRows); i++)
        {
            bool selected = i == _themeIndex;
            string id = ids[i];
            string line = (selected ? "> " : "  ") + TerminalThemes.PickerName(id, TerminalLookHost.ThemeFile) +
                (id == _themeBefore?.Id ? "  (current)" : "");
            frame.Put(listTop + i - first, 0, selected ? TerminalText.PadCell(TerminalText.Cell(line, _width), _width) : line, selected, _width);
        }
        int previewTop = listTop + listRows;
        frame.Put(previewTop, 0, TerminalText.Cell(TerminalThemes.PickerDescription(ids[_themeIndex], TerminalLookHost.ThemeFile), _width),
            limit: _width,
            tone: FrameTone.Muted);
        // The preview: panel rows (a folder, a file, a marked file, a warning), a review's path line and disk-usage bars.
        int y = previewTop + 2;
        if (y + 6 <= _height - 2)
        {
            frame.Put(y++, 0, "   Name                              Size  Modified", tone: FrameTone.Muted, role: TerminalRole.ColumnHeader);
            frame.Put(y, 0, "   docs/", role: TerminalRole.Body);
            frame.Put(y++, 3, "docs", role: TerminalRole.Folder);
            frame.Put(y++, 0, " * notes.md                          4.2K  Dec 07", tone: FrameTone.Mark);
            // The list above shows the cursor bar; a second one here would be a second bar on the page (M-37).
            frame.Put(y, 0, "   run.sh*                             88  12:30");
            frame.Put(y++, 3, "run.sh*", role: TerminalRole.Program);
            frame.Put(y++, 0, "   old.log [changed]                   12K  2025", tone: FrameTone.Warning);
            frame.Put(y, 0, "To  /home/cat/archive", role: TerminalRole.Path);
            frame.PutBar(y, 30, 12, 0.62);
            frame.Put(y++, 44, "62%", tone: FrameTone.Muted);
        }
        if (_themeMessage is { } message) frame.Put(_height - 2, 0, message, limit: _width, tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, FitKeys(_width, "Up/Down Preview  Enter Keep and save  Esc Cancel", "Up/Down Preview  Enter Save  Esc"),
            tone: FrameTone.Accent);
    }

    /// <summary>For tests: the role and LS_COLORS entry the ACTIVE panel draws <paramref name="name"/> with.</summary>
    internal (TerminalRole Role, int Ls) NameStyleForTests(string name)
    {
        for (int row = 0; row < Active.VisibleCount; row++)
            if (Active.GetVisible(row) is var entry && entry.Name == name) return NameStyle(Active, entry);
        throw new InvalidOperationException(name + " is not listed.");
    }

    /// <summary>
    /// A listed name's role and LS_COLORS entry (spec §3.3 file types and §3.8): folders, links, programs, archives,
    /// NTFS-compressed and encrypted files from what the listing and the ls -lF facts know.
    /// </summary>
    private (TerminalRole Role, int Ls) NameStyle(ListingModel listing, in EntryData entry)
    {
        var facts = FactsFor(listing, entry);
        TerminalRole role;
        LsTypeKey key;
        uint mode = facts?.Mode ?? 0;
        if (entry.Has(EntryFlags.Link) || facts?.Type == 'l')
        {
            role = TerminalRole.Link;
            // Whether its target is there comes with the facts, read off the loop: a frame stats nothing.
            key = facts is { TargetMissing: true } ? LsTypeKey.Orphan : LsTypeKey.Link;
        }
        else if (entry.IsContainer && !entry.Has(EntryFlags.Container) || entry.Kind == EntryKind.Parent)
        {
            role = TerminalRole.Folder;
            bool sticky = (mode & 0x200) != 0, otherWritable = (mode & 0x2) != 0;
            key = sticky && otherWritable ? LsTypeKey.StickyOtherWritable : otherWritable ? LsTypeKey.OtherWritable
                : sticky ? LsTypeKey.Sticky : LsTypeKey.Directory;
        }
        else if (facts?.Type is 'p' or 's' or 'b' or 'c')
        {
            role = TerminalRole.Body;
            key = facts.Type switch { 'p' => LsTypeKey.Fifo, 's' => LsTypeKey.Socket, 'b' => LsTypeKey.BlockDevice, _ => LsTypeKey.CharDevice };
        }
        else if ((mode & 0x49) != 0)
        {
            role = TerminalRole.Program;
            // As GNU ls: su where the variable colors it, else sg for a setgid program, else ex (M-41's fallbacks).
            var colors = LsColorsForTests ?? TerminalLook.Current.LsColors;
            key = (mode & 0x800) != 0 && colors?.Has(LsTypeKey.SetUid) == true ? LsTypeKey.SetUid
                : (mode & 0x400) != 0 ? LsTypeKey.SetGid : (mode & 0x800) != 0 ? LsTypeKey.SetUid : LsTypeKey.Executable;
        }
        else
        {
            role = entry.Has(EntryFlags.Container) ? TerminalRole.Archive : entry.Has(EntryFlags.Encrypted) ? TerminalRole.Encrypted
                : entry.Has(EntryFlags.Compressed) ? TerminalRole.Compressed : TerminalRole.Body;
            key = LsTypeKey.File;
        }
        var ls = LsColorsForTests ?? TerminalLook.Current.LsColors;
        if (ls?.LinkAsTarget == true && key == LsTypeKey.Link && facts is { TargetIsDirectory: true })
            key = LsTypeKey.Directory;
        int index = ls?.Match(key, entry.Name) is { } match ? ls.IndexOf(match) + 1 : 0;
        return (role, index);
    }
}
