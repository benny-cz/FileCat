using System.Collections.Concurrent;
using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Recovery;

namespace FileCat.Terminal;

/// <summary>Disk-image undelete uses the existing read-only provider and reviewed stream-copy executor.</summary>
internal sealed partial class LocalTerminalSession
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".img", ".dd", ".bin", ".raw", ".ima", ".vhd", ".001" };
    private sealed class RecoveryEvidenceView(Location location, EntryData entry)
    {
        internal Location Location { get; } = location;
        internal EntryData Entry { get; } = entry;
        internal int Scroll;

        /// <summary>How many lines the last frame showed: Page Down steps by that.</summary>
        internal int Page = 1;

        /// <summary>Page Up waits for the frame, which knows the page layout: the previous page ends above this one.</summary>
        internal bool PageUp;
    }
    private RecoveryEvidenceView? _recoveryEvidence;

    private void OpenRecoveryImage()
    {
        if (_foregroundLost || ExitPending()) return;
        if (Active.Location is { Scheme: Schemes.Recovery } scanned)
        {
            // A rescan reads the image again without the deeper searches, so what G found would go, after a search that may
            // have taken hours (the fifth review): with one made, R asks once more.
            bool searched = _recovery.DescribeFreeSpaceSearch(scanned) is { Searched: true } ||
                _recovery.DescribeDiskSearch(scanned) is { Searched: true };
            long now = Environment.TickCount64;
            if (searched && now - _rescanArmedAt > 5000)
            {
                _rescanArmedAt = now;
                _status = FitKeys(_width, "Press R again within 5 s to rescan; G's search and its finds are dropped.",
                    "R again within 5 s rescans, dropping G's search.");
                return;
            }
            _rescanArmedAt = 0;
            // Forgetting the scan takes the provider's lock, which waits while a scan in another tab runs: off the loop, and
            // the panel scans again when it is done (if it still shows this scan).
            int rescanPanel = _active;
            var rescanned = Active;
            _ = Task.Run(() =>
            {
                _recovery.Forget(scanned);
                _owner.TryPost(() =>
                {
                    if (_disposed || !ReferenceEquals(_panels[rescanPanel], rescanned) || !Equals(rescanned.Location, scanned)) return;
                    rescanned.Refresh();
                    Changed?.Invoke();
                });
            });
            _status = RecoveryProvider.IsDevice(scanned) ? "Scanning the disk again; FileCat still holds it, read-only."
                : "Scanning the image again. Its source is read-only.";
            return;
        }
        // Linux (terminal gate 1): R on a disk's block device, in /dev, reviews a scan of the live disk.
        if (OperatingSystem.IsLinux() && Active.Location is { IsFileSystem: true } devices && Active.TryGetFocused(out var node) &&
            node.Kind == EntryKind.File && !node.Has(EntryFlags.Link) && FactsFor(Active, node)?.Type == 'b')
        {
            BeginDeviceScan(Path.Join(devices.Path, node.Name));
            return;
        }
        if (Active.Location is not { IsFileSystem: true } folder ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link | EntryFlags.Unavailable | EntryFlags.Offline) ||
            !ImageExtensions.Contains(Path.GetExtension(entry.Name)))
        {
            _status = FitKeys(_width,
                "Focus a raw .img/.dd/.bin/.raw/.ima/.001 or fixed .vhd image, then press R to scan deleted items.",
                "Focus a disk image (.img .dd .bin .raw .ima .001 .vhd), then press R.",
                "Focus a .img, .dd or fixed .vhd image, then press R.");
            return;
        }
        string path = Path.Join(folder.Path, entry.Name);
        // As the desktop does: count the image's volumes off the loop, and open one volume directly (no list of one). The
        // path's refusal and the file's kind are read there too: they stat the path (review round 2, #3).
        int panel = _active;
        var opener = Active.Location;
        var paths = _paths;
        string shown = TerminalText.NameEvidence(entry.Name);
        StatusEvidence(FitKeys(_width, "Reading the volumes of " + shown + " read-only…", "Reading the image's volumes…"));
        _ = Task.Run(() =>
        {
            int volumes = 0;
            string? problem = null, refused = null;
            bool ordinary = false;
            try
            {
                refused = paths.Refusal(path);
                ordinary = refused is null && TerminalLocalFacts.IsOrdinaryFile(path);
                if (ordinary)
                {
                    using var source = new ImageFileSource(path);
                    var listed = PartitionTable.Find(source, []);
                    volumes = listed.Count + PartitionSearch.Quick(source, listed, CancellationToken.None).Count;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            { problem = ex.Message; }
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                if (refused is not null) _status = refused;
                else if (!ordinary && problem is null)
                    _status = FitKeys(_width, "This disk image is not an ordinary file. Nothing was scanned.",
                        "Not an ordinary file; nothing was scanned.");
                else if (problem is not null)
                    StatusEvidence(shown + " cannot be read as a disk image: " + TerminalText.Evidence(problem));
                else if (_active != panel || !IsLive(Page.Panels) || !Equals(Active.Location, opener))
                    _status = "The panel changed while the image was read; focus it and press R again.";
                else
                {
                    var origin = _tabs[panel][_tabIndex[panel]];
                    OpenNewTab(RecoveryProvider.ForImage(path, volumes == 1 ? 1 : null));
                    if (_tabs[panel][_tabIndex[panel]] is { } opened && !ReferenceEquals(opened, origin))
                    {
                        // Leaving the image's top closes this tab, back in the one R was pressed in.
                        opened.OpenedFrom = origin;
                        // The tab and location line name the image; the status keeps what to do next whole at any width.
                        // Focus starts on .., where Enter goes back: the hint says what the keys do on an item or a volume.
                        _status = volumes == 1
                            ? FitKeys(_width,
                                "Reading deleted items read-only. On a file: Enter shows its evidence, F3 views it, F5 reviews recovery to TARGET.",
                                "Read-only image. On a file: Enter evidence, F3 view, F5 review a copy to TARGET.",
                                "Read-only. On a file: Enter evidence, F3 view, F5 recover.")
                            : FitKeys(_width,
                                "Reading the disk's volumes read-only. On a volume: Enter opens it, F3 shows its evidence, F5 reviews recovery of all.",
                                "Read-only disk image. On a volume: Enter open, F3 evidence, F5 recover all.",
                                "Read-only. Volume: Enter open, F3 evidence, F5 recover all.");
                    }
                }
                Changed?.Invoke();
            });
        });
    }

    private void OpenRecoveryViewer(bool hex)
    {
        if (Active.Location is { Scheme: Schemes.Recovery } && Active.TryGetFocused(out var folder) &&
            folder.Kind == EntryKind.Directory)
        { OpenRecoveryEvidence(folder); return; }
        if (Active.Location is not { Scheme: Schemes.Recovery } location ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Unavailable))
        {
            _status = FitKeys(_width,
                "Choose a deleted file whose content remains available. Name-only and overwritten items cannot be viewed.",
                "Choose a file with surviving content; name-only and overwritten items have none.",
                "Choose a deleted file with surviving content to view.");
            return;
        }
        OpenRecoveryContent(location, entry, hex, Page.Panels);
    }

    private void OpenRecoveryContent(Location location, EntryData entry, bool hex, Page returnPage, bool pathChecked = false)
    {
        // The image file's refusal stats its path: read off the loop (review round 4, #7).
        if (!pathChecked)
        {
            WhenLocationAllowed(location, VisiblePage == Page.Panels ? PanelAsNow() : PageAsNow(),
                () => OpenRecoveryContent(location, entry, hex, returnPage, pathChecked: true));
            return;
        }
        var item = _recovery.GetItemRef(location, entry);
        var tag = entry.Tag as RecoveryEntryTag;
        OpenViewerWith(() => new ArchiveMemberContent(_recovery.OpenContent(item) ??
                throw new IOException("No recovered content is available for this item.")),
            hex, returnPage, "Opening this image's deleted content read-only…", "Read-only recovered content",
            RecoveryViewerCaution(tag, entry.Size));
    }

    /// <summary>
    /// What the viewer keeps on screen about recovered bytes that are not all the file's own: where the zeros are, or that
    /// its start is a guess. A message would be replaced by the next key's (the third review saw Tab clear it).
    /// </summary>
    private string? RecoveryViewerCaution(RecoveryEntryTag? tag, long size)
    {
        if (tag is null) return null;
        long zeros = tag.ZeroFilled.Sum(range => range.Length);
        string where = tag.ZeroFilled.Count == 1
            ? $"bytes 0x{tag.ZeroFilled[0].Offset:X}-0x{tag.ZeroFilled[0].Offset + tag.ZeroFilled[0].Length - 1:X}"
            : $"{TerminalText.Bytes(zeros)} in {Many(tag.ZeroFilled.Count, "range")}";
        if (tag.State == RecoveryState.Uncertain)
            return zeros > 0
                ? FitKeys(_width - 1, $"UNCERTAIN start, and {where} are zero-filled: check these bytes",
                    $"UNCERTAIN; {TerminalText.Bytes(zeros)} zero-filled")
                : FitKeys(_width - 1, "UNCERTAIN: where it starts is a guess, so these may not be its bytes",
                    "UNCERTAIN: its start is a guess");
        // A guessed run's gap was not found rather than lost: its other pieces may be intact (the seventh review).
        if (zeros > 0 && RecoveryIncomplete(tag))
            return tag.Uncertain
                ? FitKeys(_width - 1, $"INCOMPLETE, name uncertain: {where} not found, zero-filled",
                    $"INCOMPLETE, name?: {where} zero-filled", $"INCOMPLETE: {where} zero-filled",
                    $"INCOMPLETE: {TerminalText.Bytes(zeros)} of {TerminalText.Bytes(size)} zero-filled")
                : FitKeys(_width - 1, $"INCOMPLETE: {where} not found; zero-filled, not the file's bytes",
                    $"INCOMPLETE: {where} not found, zero-filled", $"INCOMPLETE: {where} zero-filled",
                    $"INCOMPLETE: {TerminalText.Bytes(zeros)} of {TerminalText.Bytes(size)} zero-filled");
        if (zeros > 0)
            return tag.Uncertain
                ? FitKeys(_width - 1, $"PARTLY LOST, name uncertain: {where} are zero-filled",
                    $"PARTLY LOST, name?: {where} zero-filled", $"PARTLY LOST: {where} zero-filled",
                    $"PARTLY LOST: {TerminalText.Bytes(zeros)} of {TerminalText.Bytes(size)} zero-filled")
                : FitKeys(_width - 1, $"PARTLY LOST: {where} are zero-filled, not the file's bytes",
                    $"PARTLY LOST: {where} are zero-filled", $"PARTLY LOST: {where} zero-filled",
                    $"PARTLY LOST: {TerminalText.Bytes(zeros)} of {TerminalText.Bytes(size)} zero-filled");
        // A guessed name was only a message before, which Tab or F8 replaced (the fourth review).
        return tag.Uncertain
            ? FitKeys(_width - 1, "NAME UNCERTAIN: the name is FileCat's best guess; check the content", "NAME UNCERTAIN: a guessed name")
            : null;
    }

    private void OpenRecoveryEvidence(EntryData entry)
    {
        if (Active.Location is not { Scheme: Schemes.Recovery } location || entry.Tag is not IDisplayDetails)
        { _status = "This deleted-item row has no source evidence to display."; return; }
        _recoveryEvidence = new RecoveryEvidenceView(location, entry);
        _page = Page.RecoveryEvidence;
        _status = "";
    }

    private void RecoveryEvidenceKey(KeyChord key)
    {
        if (_recoveryEvidence is not { } view || key.Mods != KeyMods.None) return;
        _status = "";
        switch (key.Key)
        {
            case "Escape": _recoveryEvidence = null; _page = Page.Panels; break;
            // The page names F3 and F5 for this very item, so they act on it here too (the review found them silent).
            case "F3" when CanViewRecovered(view.Entry):
                OpenRecoveryContent(view.Location, view.Entry, hex: false, Page.RecoveryEvidence);
                break;
            case "F5" when !view.Entry.Has(EntryFlags.Unavailable):
                if (!Equals(Active.Location, view.Location))
                { _status = "The panel moved away from this item; review it from its folder."; break; }
                var item = _recovery.GetItemRef(view.Location, view.Entry);
                _page = Page.Panels;
                OpenExtractReview([item]);
                // Esc from that review returns here, as Esc from the viewer does; a refusal shows on the panels instead.
                if (_page == Page.ExtractReview && _extract is { } review) review.ReturnPage = Page.RecoveryEvidence;
                else _recoveryEvidence = null;
                break;
            case "Up": view.Scroll = Math.Max(0, view.Scroll - 1); break;
            case "Down": view.Scroll++; break;
            case "PageUp": view.PageUp = true; break;
            case "PageDown": view.Scroll += Math.Max(1, view.Page); break;
            case "Home": view.Scroll = 0; break;
            case "End": view.Scroll = int.MaxValue; break;
        }
    }

    private void DrawRecoveryEvidence(TerminalFrame frame)
    {
        if (_recoveryEvidence is not { } view || view.Entry.Tag is not IDisplayDetails evidence) return;
        var tag = view.Entry.Tag as RecoveryEntryTag;
        bool unavailable = view.Entry.Has(EntryFlags.Unavailable);
        frame.Put(0, 0, view.Entry.Tag is RecoveryVolumeTag ? "=^.^=  VOLUME EVIDENCE / READ-ONLY IMAGE"
            : tag is { Live: true, DeletedFolder: false } ? view.Entry.IsContainer ? "=^.^=  FOLDER EVIDENCE / READ-ONLY IMAGE"
                : "=^.^=  FILE EVIDENCE / READ-ONLY IMAGE"
            : "=^.^=  DELETED-ITEM EVIDENCE / READ-ONLY IMAGE", true, tone: FrameTone.Accent);
        // The state in its own tone: a whole file in the success tone; bytes not all its own, or none, as a warning.
        string state = TerminalText.Evidence(RecoveryStateName(evidence));
        frame.Put(1, 0, state, tone: RecoveryStateWarns(view.Entry.Tag) || unavailable
            ? FrameTone.Warning : tag is { State: RecoveryState.Recoverable } ? FrameTone.Success : FrameTone.Target);
        // The item it is about stays on screen while the page scrolls (a volume is FileCat's label, not quoted).
        frame.Put(1, TerminalText.Width(state) + 2, view.Entry.Tag is RecoveryVolumeTag ? TerminalText.Evidence(view.Entry.Name)
            : TerminalText.NameEvidence(view.Entry.Name), limit: Math.Max(1, _width - TerminalText.Width(state) - 2));
        // Every line wraps whole at words, warnings included: a clipped "missing ranges become zero bytes" or "the name is
        // uncertain" would hide what the recovered bytes are (60x18 and 80x24 cut both before).
        var lines = new List<(string Text, FrameTone Tone)>();
        var headings = new HashSet<int>();
        void Add(string text, FrameTone tone) =>
            lines.AddRange(TerminalText.WordWrap(text, Math.Max(1, _width - 2)).Select(line => (line, tone)));
        void Heading(string text)
        {
            headings.Add(lines.Count);
            Add(text, FrameTone.Muted);
        }
        // A labelled value wraps under itself, not under its label (a wrapped "deleted.img" read as a label of its own).
        void Labeled(string label, string value, FrameTone tone)
        {
            const int Labels = 10;
            bool first = true;
            foreach (string part in TerminalText.WordWrap(value, Math.Max(1, _width - 2 - Labels)))
            {
                lines.Add(((first ? label.PadRight(Labels) : new string(' ', Labels)) + part, tone));
                first = false;
            }
        }
        // Where it is, part by part: the image or disk on this computer, the volume in it, the item's path inside the volume.
        // One quoted string joining them read as if "deleted items/" were a folder inside the image.
        Heading("SOURCE");
        var location = view.Location;
        if (location.Container is { } source)
            Labeled(source.IsFileSystem ? "Image" : "Disk", TerminalText.PathEvidence(source.Path), FrameTone.Default);
        if (view.Entry.Tag is RecoveryVolumeTag volumeTag) AddVolumeEvidence(volumeTag);
        else AddItemEvidence();
        Add("The source image is never changed by viewing or recovery.", FrameTone.Muted);
        // A message takes the line counter's row and keeps the range beside it: a message alone hid that a line was
        // below, the read-only sentence after a closed review (the eleventh review). The longest range sets the room.
        string most = UiCount(lines.Count);
        // The message as shown, escaped once (H-17): it was drawn as set, so outside text in it reached the screen raw.
        string message = StatusShown;
        bool withRange = message.Length > 0 &&
            TerminalText.Width(message) + TerminalText.Width($"  Lines {most}-{most}/{most}") <= _width;
        // The spacer row above the counter holds one more line when that shows the whole page (the ninth review), and
        // when a message has no room for the range, so no line is hidden without a sign.
        int visible = Math.Max(1, lines.Count == _height - 5 && !withRange ? _height - 5 : _height - 6);
        // The heading of the section a line is in: the nearest one above it with no blank line between.
        int SectionOf(int at)
        {
            for (int i = at; i >= 0 && lines[i].Text.Length > 0; i--)
                if (headings.Contains(i)) return i;
            return -1;
        }
        // A page that starts inside a section repeats its heading, "…, continued", on its first row: a hex range
        // without "offsets in the image" or "in the file" above it was ambiguous (the eighth review). The last page
        // then shows one line fewer, so it may start one line later.
        int maxScroll = Math.Max(0, lines.Count - visible);
        if (maxScroll > 0 && SectionOf(maxScroll) is >= 0 and var last && last < maxScroll)
            maxScroll = Math.Min(lines.Count - 1, maxScroll + 1);
        // The last page never starts on the blank row between sections.
        while (maxScroll > 0 && maxScroll < lines.Count - 1 && lines[maxScroll].Text.Length == 0) maxScroll++;
        // The repeated heading of a page that starts at scroll, or -1.
        int StickyAt(int scroll) => scroll > 0 && SectionOf(scroll) is >= 0 and var section && section < scroll ? section : -1;
        // A heading never ends a screen with its lines on the next: "DATA RUNS" over a blank row read as "no runs" (the
        // fifth review). It moves down with them, and Page Down steps by what was shown.
        int ShownFrom(int scroll)
        {
            int count = Math.Min(StickyAt(scroll) >= 0 ? visible - 1 : visible, lines.Count - scroll);
            if (count > 1 && scroll + count < lines.Count && headings.Contains(scroll + count - 1)) count--;
            return Math.Max(1, count);
        }
        // Page Up is Page Down backwards: the previous page ends on the line above this one's top, so no line is
        // skipped (stepping back a whole screen skipped what a repeated heading had pushed down, the ninth review).
        if (view.PageUp)
        {
            view.PageUp = false;
            int target = Math.Min(view.Scroll, maxScroll), start = Math.Max(0, target - visible);
            while (start < target && start + ShownFrom(start) < target) start++;
            while (start + 1 < target && (lines[start].Text.Length == 0 || lines[start].Text.StartsWith("          ", StringComparison.Ordinal)))
                start++;
            view.Scroll = start;
        }
        view.Scroll = Math.Clamp(view.Scroll, 0, maxScroll);
        int sticky = StickyAt(view.Scroll);
        int shown = Math.Min(ShownFrom(view.Scroll), lines.Count - view.Scroll);
        view.Page = shown;
        int row = 3;
        if (sticky >= 0) frame.Put(row++, 0, lines[sticky].Text + ", continued", limit: _width, tone: FrameTone.Muted);
        for (int i = view.Scroll; i < view.Scroll + shown; i++)
            frame.Put(row++, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        // A review closed from here says so here (it said so only on the panels, out of sight).
        string range = $"{UiCount(view.Scroll + 1)}-{UiCount(view.Scroll + shown)}/{UiCount(lines.Count)}";
        frame.Put(_height - 2, 0, message.Length == 0 ? "Evidence lines " + range : withRange ? message + "  Lines " + range : message,
            tone: FrameTone.Muted);
        string actions = (CanViewRecovered(view.Entry) ? "  F3 View" : "") + (unavailable ? "" : "  F5 Recover");
        // Every evidence page names its keys alike at one width: the words are chosen for the most actions a page has,
        // and Esc keeps one name everywhere (three spellings across pages read as three behaviours, the eleventh review).
        string navigation = FitKeys(_width - TerminalText.Width("  F3 View  F5 Recover  Esc Back"),
            "Up/Down PgUp/PgDn Scroll  Home/End Jump", "Up/Down PgUp/PgDn Home/End", "Up/Down PgUp/PgDn");
        frame.Put(_height - 1, 0, navigation + actions + "  Esc Back", limit: _width, tone: FrameTone.Accent);

        // A volume of its own page: where it lies in the disk, how large it is, what found it and what it holds.
        void AddVolumeEvidence(RecoveryVolumeTag volume)
        {
            var volumeLocation = _recovery.GetChildLocation(location, view.Entry);
            Labeled("Volume", volumeLocation?.Session ?? TerminalText.Evidence(view.Entry.Name), FrameTone.Default);
            if (volume.Facts is not { } facts)
            {
                lines.Add(("", FrameTone.Default));
                Heading("NOTES");
                if (RecoveryDetailsText(volume) is { Length: > 0 } why) Add(why, FrameTone.Warning);
                Add("FileCat could not read this volume's file system; nothing in it can be recovered here.", FrameTone.Warning);
                return;
            }
            Labeled("Position", $"0x{facts.Offset:X}-0x{facts.Offset + facts.Length - 1:X} (starts at {TerminalText.Bytes(facts.Offset)})",
                FrameTone.Default);
            Labeled("Size", $"{TerminalText.Bytes(facts.Length)} ({Many(facts.Length, "byte")})", FrameTone.Default);
            if (facts.Label is { } label) Labeled("Label", TerminalText.NameEvidence(label), FrameTone.Default);
            Labeled("Found", facts.Origin switch
            {
                VolumeOrigin.Table => facts.DamagedStart
                    ? "in the partition table; its first sector is damaged, so its file system was read from a backup"
                    : "in the partition table",
                VolumeOrigin.BackupTable => "only in the backup partition table; the table at the disk's start is damaged or erased",
                _ => "by searching; no partition table lists it (a deleted partition, or an erased table)",
            }, facts.Origin == VolumeOrigin.Table && !facts.DamagedStart ? FrameTone.Default : FrameTone.Warning);
            Labeled("Holds", facts.WholeFileSystem ? Many(facts.Count, "file") + ", all listed: its file system is lost as a whole"
                : Many(facts.Count, "deleted item"), FrameTone.Default);
            if (RecoveryInsideText(volume.Inside) is { Length: > 0 } below)
                Labeled("Damage", below.Replace(" inside", "", StringComparison.Ordinal), FrameTone.Warning);
            lines.Add(("", FrameTone.Default));
            Add(facts.Count == 0 ? "Nothing in it can be recovered."
                : $"F5 reviews recovery of {(facts.Count == 1 ? "its one item" : "all " + Many(facts.Count, "item"))} to the TARGET folder.",
                FrameTone.Default);
        }

        // A deleted file or folder: its place, size and times, the runs its bytes come from, and what FileCat noticed.
        void AddItemEvidence()
        {
            if (location.Session is { } volume)
                Labeled("Volume", volume + (_recovery.FileSystemOf(location) is { } fileSystem ? ", " + fileSystem : ""), FrameTone.Default);
            Labeled("Item", TerminalText.PathEvidence(RecoveryItemPath(location, view.Entry.Name)), FrameTone.Default);
            // What the image's entry records: the size before any review, and its times as the local focus line shows them.
            long size = view.Entry.Size, zeros = RecoveryZeroBytes(view.Entry.Tag);
            if (view.Entry.Kind == EntryKind.File && size >= 0)
                Labeled("Size", TerminalText.Bytes(size) + (size < 1024 ? "" : $" ({Many(size, "byte")})") +
                    (zeros > 0 ? $"; {TerminalText.Bytes(zeros)} zero-filled" : ""), zeros > 0 ? FrameTone.Warning : FrameTone.Default);
            if (view.Entry.ModifiedUtc is { } modified) Labeled("Modified", RecordedTime(modified), FrameTone.Default);
            if (view.Entry.CreatedUtc is { } created) Labeled("Created", RecordedTime(created), FrameTone.Default);
            if (view.Entry.ModifiedUtc is not null || view.Entry.CreatedUtc is not null)
                Add(_recovery.FileSystemOf(location) is { } timeSystem && timeSystem.StartsWith("FAT", StringComparison.Ordinal)
                    ? "FAT records local time with no time zone, and modified times only to 2 seconds."
                    : "Times are shown in this computer's time zone.", FrameTone.Muted);
            // Where the bytes come from: each run's place in the image and what holds that place now, the evidence behind
            // a state that has no notes of its own.
            if (tag is { } stored && (stored.Runs.Count > 0 || stored.Resident))
            {
                lines.Add(("", FrameTone.Default));
                // A deleted folder's run is where its list of contents starts (the sixth review asked where it is).
                Heading(stored.Resident ? "DATA  stored inside its file-system entry"
                    : view.Entry.IsContainer ? "LIST OF CONTENTS (where it starts, in the image)" : "DATA RUNS (offsets in the image)");
                foreach (var run in stored.Runs.Take(8))
                    Add((run.ImageOffset is { } at ? $"0x{at:X}-0x{at + run.Length - 1:X}" : "no offset") +
                        $"  {TerminalText.Bytes(run.Length)}  {RunState(run.State)}",
                        run.State is ExtentState.InUse or ExtentState.Unreadable ? FrameTone.Warning : FrameTone.Default);
                if (stored.RunCount > 8) Add("and " + Many(stored.RunCount - 8, "more run"), FrameTone.Default);
                // Past the first cluster a FAT run is FileCat's guess, not a record (the sixth review saw it shown as fact).
                if (stored.RunGuessed && !view.Entry.IsContainer && stored.Runs.Count > 0 && stored.Runs[0].ImageOffset is { } first)
                    Add($"Only the first cluster (0x{first:X}) is recorded; " + (stored.Runs.Count == 1
                        ? "past it, this run is FileCat's guess."
                        : "the rest of this one run is FileCat's guess; each part's line says what holds it now."), FrameTone.Default);
            }
            lines.Add(("", FrameTone.Default));
            Heading("NOTES");
            // Notes in the item's own tone: a warning only where its bytes are not all its own (a deleted folder whose list
            // survives is good news, the fourth review). A folder's count is in the guidance below.
            // A folder's note says what it holds; a whole file's, why its bytes should be its own.
            string notes = tag is null ? RecoveryDetailsText(evidence) : RecoveryNotesText(tag, holds: view.Entry.IsContainer);
            bool calm = tag is null or { DeletedFolder: true } or { State: null } or { State: RecoveryState.Recoverable, Uncertain: false };
            if (notes.Length == 0) Add("FileCat has no further notes for this item.", FrameTone.Muted);
            else Add(notes, calm ? FrameTone.Default : FrameTone.Warning);
            if (tag is null) return;
            if (tag.Uncertain)
                Add("The surviving name is uncertain; verify the recovered bytes before using them.", FrameTone.Warning);
            // Where the zeros are, in the file's own offsets, as the viewer counts them.
            if (tag.ZeroFilled.Count > 0)
            {
                lines.Add(("", FrameTone.Default));
                Heading("ZERO-FILLED RANGES (offsets in the file)");
                foreach (var (offset, length) in tag.ZeroFilled.Take(8))
                    Add($"0x{offset:X}-0x{offset + length - 1:X}  {TerminalText.Bytes(length)}", FrameTone.Warning);
                if (tag.ZeroFilled.Count > 8) Add("and " + Many(tag.ZeroFilled.Count - 8, "more range"), FrameTone.Warning);
            }
            lines.Add(("", FrameTone.Default));
            // A folder first: a deleted folder's own state reads "name only", yet F5 recovers what it holds (the fourth
            // review saw "No file content is available" above an F5 that worked).
            if (view.Entry.IsContainer)
            {
                // "No file data", not "no bytes": a FAT folder's list of contents is bytes of its own (the fifth review).
                Add(tag.DeletedInside > 0
                    ? $"A folder holds no file data of its own. F5 reviews recovery of its {Many(tag.DeletedInside, "deleted item")} to the TARGET folder."
                    : "A folder holds no file data of its own, and nothing deleted was found below it.", FrameTone.Default);
                if (RecoveryInsideText(tag.Inside) is { Length: > 0 } below)
                    Add("Of those, " + below.Replace(" inside", "", StringComparison.Ordinal) + ": see each file's own page.", FrameTone.Warning);
            }
            else if (unavailable)
                Add("No file content is available for F3 or F5.", FrameTone.Warning);
            else
                Add(zeros > 0 ? "F3 views the recovered bytes with their zero-filled ranges; F5 reviews a copy to the TARGET folder."
                    : tag.State == RecoveryState.Uncertain ? "F3 views the bytes from its guessed start; F5 reviews a copy to the TARGET folder."
                    : "F3 views its bytes; F5 reviews a copy to the TARGET folder.", FrameTone.Default);
        }
    }

    /// <summary>A deeper search G offers in a scanned image: a FAT volume's free space, or a disk's space in no partition.</summary>
    private sealed class RecoverySearchView(Location location, IReadOnlyList<RecoverySearchKind> kinds)
    {
        internal Location Location { get; } = location;
        internal IReadOnlyList<RecoverySearchKind> Kinds { get; } = kinds;
        internal int Choice;
    }
    private RecoverySearchView? _recoverySearchView;

    /// <summary>The panel listing a deeper search runs in, until that listing settles; Esc there stops it.</summary>
    private ListingModel? _recoverySearchListing;

    /// <summary>The running search's kind, the bytes it reads, and the level's item count before it, to say what it found.</summary>
    private (RecoverySearchKind Kind, long Bytes, int? Before)? _recoverySearchRun;

    /// <summary>When R last asked to be pressed again before a rescan drops a search's finds.</summary>
    private long _rescanArmedAt;

    /// <summary>Whether G has a search to offer at <paramref name="location"/>.</summary>
    private bool RecoverySearchOpen(Location location) =>
        _recovery.DescribeFreeSpaceSearch(location) is { Searched: false } || _recovery.DescribeDiskSearch(location) is { Searched: false };

    private void OpenRecoverySearch()
    {
        if (Active.Location is not { Scheme: Schemes.Recovery } location) return;
        if (Active.State == ListingState.Loading || Active.IsRefreshing)
        {
            _status = ReferenceEquals(_recoverySearchListing, Active) ? "A search is running here; Esc stops it."
                : $"The image is still being listed; press {DeeperSearchKey} when it is done.";
            return;
        }
        var kinds = new List<RecoverySearchKind>();
        if (_recovery.DescribeFreeSpaceSearch(location) is { Searched: false }) kinds.Add(RecoverySearchKind.FreeSpace);
        if (_recovery.DescribeDiskSearch(location) is { Searched: false }) kinds.Add(RecoverySearchKind.Disk);
        if (kinds.Count == 0)
        {
            _status = _recovery.DescribeFreeSpaceSearch(location) is { Searched: true } ? "This volume's free space was searched already."
                : _recovery.DescribeDiskSearch(location) is { Searched: true } ? "This disk's space in no partition was searched already."
                : location.Session is null ? "This disk has no space outside its partitions to search."
                : FitKeys(_width, (_viKeys ? "The deeper search reads" : "G searches") +
                    " a FAT volume's free space or a disk's space in no partition; neither is here.",
                    "Nothing to search here: no FAT free space, no gaps.");
            return;
        }
        _recoverySearchView = new RecoverySearchView(location, kinds);
        _page = Page.RecoverySearch;
    }

    private void RecoverySearchKey(KeyChord key)
    {
        if (_recoverySearchView is not { } view || key.Mods != KeyMods.None) return;
        switch (key.Key)
        {
            case "Escape":
                _recoverySearchView = null;
                _page = Page.Panels;
                _status = "Search not started; nothing more was read.";
                break;
            case "Up": view.Choice = Math.Max(0, view.Choice - 1); break;
            case "Down": view.Choice = Math.Min(view.Kinds.Count - 1, view.Choice + 1); break;
            case "Enter": StartRecoverySearch(view); break;
        }
    }

    private void StartRecoverySearch(RecoverySearchView view)
    {
        _recoverySearchView = null;
        _page = Page.Panels;
        if (!Equals(Active.Location, view.Location) || Active.State == ListingState.Loading || Active.IsRefreshing)
        { _status = $"The panel moved or is listing; press {DeeperSearchKey} there again."; return; }
        if (view.Kinds[view.Choice] == RecoverySearchKind.Disk)
        {
            // What the search finds appears among the disk's volumes, as on the desktop: it runs where they are listed.
            var volumes = new Location(Schemes.Recovery, string.Empty, view.Location.Container);
            _recoverySearchRun = (RecoverySearchKind.Disk, _recovery.DescribeDiskSearch(view.Location)?.Unpartitioned ?? 0,
                _recovery.ItemCount(volumes));
            _recovery.SearchDisk(view.Location);
            if (Equals(Active.Location, volumes)) Active.Refresh();
            else NavigateActive(volumes);
        }
        else
        {
            _recoverySearchRun = (RecoverySearchKind.FreeSpace, _recovery.DescribeFreeSpaceSearch(view.Location)?.FreeBytes ?? 0,
                _recovery.ItemCount(view.Location));
            _recovery.SearchFreeSpace(view.Location);
            Active.Refresh();
        }
        _recoverySearchListing = Active;
        // The panel's message line shows the search's progress and how to stop it.
        _status = "";
    }

    private void DrawRecoverySearch(TerminalFrame frame)
    {
        if (_recoverySearchView is not { } view) return;
        var kind = view.Kinds[view.Choice];
        frame.Put(0, 0, kind == RecoverySearchKind.Disk ? "=^.^=  SEARCH FOR LOST PARTITIONS / READ-ONLY IMAGE"
            : "=^.^=  SEARCH FREE SPACE / READ-ONLY IMAGE", true, tone: FrameTone.Accent);
        var lines = new List<(string Text, FrameTone Tone)>();
        void Add(string text, FrameTone tone) =>
            lines.AddRange(TerminalText.WordWrap(text, Math.Max(1, _width - 2)).Select(line => (line, tone)));
        if (view.Kinds.Count > 1)
        {
            for (int i = 0; i < view.Kinds.Count; i++)
                lines.Add(((i == view.Choice ? "> " : "  ") + (view.Kinds[i] == RecoverySearchKind.Disk
                    ? "Search this disk for lost partitions" : "Search this volume's free space"),
                    i == view.Choice ? FrameTone.Mark : FrameTone.Default));
            lines.Add(("", FrameTone.Default));
        }
        long bytes = 0;
        // What each search reads, said as it is: the partition search checks where partitions start (every megabyte and old
        // cylinder boundary), it does not read every byte (the fifth review).
        if (kind == RecoverySearchKind.Disk && _recovery.DescribeDiskSearch(view.Location) is { } disk)
        {
            bytes = disk.Unpartitioned;
            Add($"The scan looked where partitions usually start. This search checks every megabyte boundary and every old " +
                $"cylinder boundary in the {TerminalText.Bytes(bytes)} that no partition holds, for FAT, exFAT and NTFS partitions " +
                "that were deleted or whose table was lost; a damaged first sector is read from a FAT32, exFAT or NTFS backup. " +
                "Other file systems (ext4, XFS, Btrfs, APFS, HFS+) are not recognized.", FrameTone.Default);
        }
        else if (_recovery.DescribeFreeSpaceSearch(view.Location) is { } free)
        {
            bytes = free.FreeBytes;
            Add($"The scan read what the file system records. This search also reads all {TerminalText.Bytes(bytes)} of " +
                $"free space on this {_recovery.FileSystemOf(view.Location) ?? "FAT"} volume, once and in order, for deleted folders' " +
                "lists of contents that FAT no longer points to.", FrameTone.Default);
            if (free.OpenListings > 0)
                Add(free.OpenListings == 1 ? "One deleted folder's list may go on there."
                    : $"{Many(free.OpenListings, "deleted folder")}' lists may go on there.", FrameTone.Default);
        }
        lines.Add(("", FrameTone.Default));
        // How long, for this size: a 142 KiB read needs no warning about hours.
        Add("Nothing is written to the image. " + (bytes < 256L * 1024 * 1024 ? "At this size it takes a moment. "
                : kind == RecoverySearchKind.Disk ? "On a large disk it can take minutes or hours. " : "It can take minutes. ") +
            "Esc in the panel stops the search, and what the scan found before stays listed.", FrameTone.Muted);
        for (int i = 0; i < lines.Count && 2 + i < _height - 1; i++)
            frame.Put(2 + i, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        frame.Put(_height - 1, 0, view.Kinds.Count > 1 ? "Up/Down Choose  Enter Search  Esc Cancel" : "Enter Search  Esc Cancel",
            tone: FrameTone.Accent);
    }

    /// <summary>
    /// The terminal's words where a deeper search could find more (the provider's name the desktop's Tools menu): what G
    /// reads, or that it read it. One panel row at 60 columns holds each.
    /// </summary>
    private string RecoverySearchHintText(RecoverySearchHint hint)
    {
        // Each fits one 39-cell panel row at 80 columns, "! " included (the fifth review saw "G sear..." there).
        string bytes = TerminalText.Bytes(hint.Bytes);
        // In vi mode G is the end: the search is in the palette, : then search (M-47).
        string offer = _viKeys ? ":search" : "G searches";
        string text = hint.Kind switch
        {
            RecoverySearchKind.Disk when hint.Searched => $"{bytes} in no partition: searched",
            RecoverySearchKind.Disk => $"{bytes} in no partition: {offer}",
            _ when hint.Searched => $"Free space ({bytes}): searched",
            _ when hint.OpenListings > 0 => "Free space may hold more: " + offer,
            _ => $"Free space ({bytes}): {offer}",
        };
        // A finished search is a notice, an available one an offer; neither is a warning (the eighth review).
        if (hint.Searched) SearchDoneNotices.TryAdd(text, 0);
        else SearchOfferNotices.TryAdd(text, 0);
        return text;
    }

    /// <summary>The key that starts a deeper search: G, or the palette in vi mode, where G is the end (M-47).</summary>
    private string DeeperSearchKey => _viKeys ? ": then Search deeper" : "G";

    /// <summary>Hint texts that offer a search G can run, shown in the accent tone with "+".</summary>
    private static readonly ConcurrentDictionary<string, byte> SearchOfferNotices = new(StringComparer.Ordinal);

    /// <summary>Hint texts that report a finished search, shown muted and without "!".</summary>
    private static readonly ConcurrentDictionary<string, byte> SearchDoneNotices = new(StringComparer.Ordinal);

    /// <summary>What a finished search found: the bytes it covered and how many more items the level lists now.</summary>
    private string RecoverySearchDone(ListingModel listing)
    {
        if (_recoverySearchRun is not { } run || listing.Location is not { } location) return "Search done.";
        _recoverySearchRun = null;
        int found = _recovery.ItemCount(location) is { } after && run.Before is { } before ? Math.Max(0, after - before) : -1;
        string bytes = TerminalText.Bytes(run.Bytes);
        return run.Kind == RecoverySearchKind.Disk
            ? found switch
            {
                // It checks where partitions start, not every byte: the result says so (the seventh review).
                0 => FitKeys(_width, $"Partition search done: no FAT, exFAT or NTFS partition start found in {bytes}.",
                    $"Partition search: no FAT/exFAT/NTFS start found in {bytes}.", $"Partition search: none found in {bytes}."),
                > 0 => FitKeys(_width, $"Partition search done: {Many(found, "lost partition")} found in {bytes} and listed.",
                    $"Partition search: {Many(found, "partition")} found."),
                _ => "Partition search done.",
            }
            : found switch
            {
                0 => FitKeys(_width, $"Free-space search done: {bytes} read, no more deleted items found.",
                    $"Free-space search: {bytes} read, nothing new."),
                > 0 => FitKeys(_width, $"Free-space search done: {bytes} read, {Many(found, "more deleted item")} found.",
                    $"Free-space search: {Many(found, "item")} found."),
                _ => "Free-space search done.",
            };
    }

    /// <summary>
    /// A location as panels show it, escaped. A deleted-items location escapes each name read from the image on its own
    /// and joins them with FileCat's own separator (">" in ASCII): escaping the joined text made it "\u{203A}" in every
    /// ASCII panel, as if it were a look-alike in a name (the fourth review).
    /// </summary>
    private string ShownPath(ListingModel listing) => listing.Location is { Scheme: Schemes.Recovery } recovery
        ? RecoveryShownPath(recovery) : listing.Location is { } location ? ShownLocationPath(location, listing.Provider) : "";

    private string RecoveryShownPath(Location location)
    {
        var (source, volume, folders) = _recovery.GetDisplayParts(location);
        return TerminalText.BarePathEvidence(source) + RecoveryPathSuffix(volume, folders);
    }

    private static string RecoveryPathSuffix(string? volume, IReadOnlyList<string> folders) =>
        " › deleted items" + (volume is null ? "" : " › " + volume) +
        (folders.Count == 0 ? "" : " › " + string.Join("/", folders.Select(TerminalText.Evidence)));

    /// <summary>A recovery review's From: the image quoted, its end kept, then FileCat's words and the folder unquoted.</summary>
    private string RecoveryFrom(Location origin, int cells)
    {
        var (source, volume, folders) = _recovery.GetDisplayParts(origin);
        string suffix = RecoveryPathSuffix(volume, folders);
        int keep = Math.Min(24, cells / 2);
        if (TerminalText.Width(suffix) > cells - keep) suffix = TerminalText.TailCell(suffix, Math.Max(4, cells - keep));
        return QuotedTail(source, cells - TerminalText.Width(suffix)) + suffix;
    }

    /// <summary>An item's path inside its volume, "/old/overwritten.txt" (the ordinals of shared names left out), unescaped.</summary>
    private static string RecoveryItemPath(Location folder, string name) =>
        "/" + string.Join("/", folder.Path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => segment.Split('\0')[0]).Append(name));

    /// <summary>Whether .. at this image's top closes its tab: the tab R opened on it, while the tab it came from is open.</summary>
    private bool ImageTabClosable()
    {
        var tabs = _tabs[_active];
        var current = tabs[_tabIndex[_active]];
        return current.OpenedFrom is { } origin && tabs.Count > 1 && tabs.Contains(origin) &&
            !_origins.Values.Any(owner => ReferenceEquals(owner.Listing, current.Listing));
    }

    /// <summary>
    /// Leaves a disk image's top by closing the tab its R opened, back in the tab it came from with the image focused: going
    /// up in place left a second tab on the same folder, and the next R opened a third (the fourth review). False when that
    /// tab is gone; .. then opens the image's folder in this tab, as before.
    /// </summary>
    private bool CloseImageTab(string? imageName)
    {
        if (!ImageTabClosable()) return false;
        var tabs = _tabs[_active];
        var closing = tabs[_tabIndex[_active]];
        var origin = closing.OpenedFrom!;
        ActivateTab(tabs.IndexOf(origin));
        tabs.Remove(closing);
        _tabIndex[_active] = tabs.IndexOf(origin);
        if (ReferenceEquals(_recoverySearchListing, closing.Listing)) _recoverySearchListing = null;
        closing.CloseArchiveViews();
        closing.Listing.Dispose();
        if (imageName is not null) Active.FocusName(imageName);
        _status = "Closed the image's tab; back in its folder.";
        return true;
    }

    /// <summary>What holds a run's place in the image now.</summary>
    private static string RunState(ExtentState state) => state switch
    {
        // Short enough that a run's line fits whole at 60 columns; the zero ranges below say what reads back as zeros (an
        // overwritten file's runs read back as nothing at all).
        ExtentState.Free => "unallocated now",
        ExtentState.InUse => "in use by other data now",
        ExtentState.Unreadable => "not readable",
        ExtentState.Zero => "sparse, zeros by design",
        ExtentState.Owned => "still allocated to it",
        _ => state.ToString(),
    };

    private static bool CanViewRecovered(in EntryData entry) =>
        entry.Kind == EntryKind.File && !entry.Has(EntryFlags.Unavailable);

    /// <summary>A time the image's entry records, as the local focus line shows times (the wall time on this computer).</summary>
    private static string RecordedTime(DateTime utc)
    {
        var local = utc.ToLocalTime();
        string text = local.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        // What the file system records below a second shows too (FAT keeps creation times to 10 ms: ".59").
        long milliseconds = local.Ticks % TimeSpan.TicksPerSecond / TimeSpan.TicksPerMillisecond;
        return milliseconds == 0 ? text : text + "." + milliseconds.ToString("D3", CultureInfo.InvariantCulture).TrimEnd('0');
    }

    /// <summary>
    /// A deleted item whose bytes are not all its own, or whose name is not certain, says so in the list itself, not only on
    /// its evidence page: a partly lost file looked whole beside a recoverable one (the independent review's H1).
    /// </summary>
    private static string RecoveryRowTag(in EntryData entry) => RecoveryStateTag(entry.Tag);

    /// <summary>
    /// The list tag of a deleted item, named as its state is ("Partly lost", "Uncertain"): partly lost, a guessed start, a
    /// guessed name, or a deleted folder (whose files carry their own tags); none for a whole file or a folder that exists.
    /// </summary>
    private static string RecoveryStateTag(object? tag) => tag switch
    {
        RecoveryVolumeTag { Facts: null } => " [unknown fs]",
        RecoveryVolumeTag volume => " [" + TerminalText.Evidence(volume.FileSystem) + "]",
        // Everything in a deleted-items list is deleted unless tagged otherwise: "[deleted]" on one folder implied that
        // untagged files were not (the fifth review).
        RecoveryEntryTag { DeletedFolder: true } => "",
        RecoveryEntryTag recovery => recovery.State switch
        {
            RecoveryState.Partial => (RecoveryIncomplete(recovery) ? " [incomplete" : " [partly lost") + (recovery.Uncertain ? ", name?]" : "]"),
            RecoveryState.Uncertain => recovery.Uncertain ? " [uncertain, name?]" : " [uncertain]",
            RecoveryState.Recoverable when recovery.Uncertain => " [name?]",
            RecoveryState.Overwritten => " [overwritten]",
            RecoveryState.NameOnly => " [name only]",
            _ => recovery.Live ? " [not deleted]" : "",
        },
        _ => "",
    };

    /// <summary>
    /// A review root's state in its row: uncertain, how much is lost, a guessed name, a deleted folder, and the partly lost
    /// and uncertain files inside a folder or volume, so the row that holds the damage says so.
    /// </summary>
    private static string RecoveryRootState(object? details)
    {
        var parts = new List<string>();
        RecoveryInside inside = default;
        switch (details)
        {
            case RecoveryVolumeTag volume:
                inside = volume.Inside;
                break;
            case RecoveryEntryTag { DeletedFolder: true } folder:
                inside = folder.Inside;
                break;
            case RecoveryEntryTag { State: null } live:
                parts.Add("not deleted");
                inside = live.Inside;
                break;
            case RecoveryEntryTag tag:
                long zeros = tag.ZeroFilled.Sum(range => range.Length);
                if (tag.State == RecoveryState.Uncertain) parts.Add("uncertain");
                // Bytes a guessed run (FAT) found in use were not found, not lost: they may be intact elsewhere.
                if (zeros > 0) parts.Add(TerminalText.Bytes(zeros) + (tag.Loss is { Guessed: true } ? " not found" : " lost"));
                else if (tag.State == RecoveryState.Partial) parts.Add(RecoveryIncomplete(tag) ? "incomplete" : "partly lost");
                if (tag.Uncertain) parts.Add("name?");
                break;
        }
        if (RecoveryInsideText(inside) is { Length: > 0 } below) parts.Add(below);
        return parts.Count == 0 ? "" : " [" + string.Join(", ", parts) + "]";
    }

    /// <summary>"2 partly lost, 1 uncertain inside", or nothing.</summary>
    private static string RecoveryInsideText(RecoveryInside inside) =>
        inside.Partial == 0 && inside.Uncertain == 0 && inside.Incomplete == 0 ? "" : string.Join(", ", new[]
        {
            inside.Partial == 0 ? null : UiCount(inside.Partial) + " partly lost",
            inside.Incomplete == 0 ? null : UiCount(inside.Incomplete) + " incomplete",
            inside.Uncertain == 0 ? null : UiCount(inside.Uncertain) + " uncertain",
        }.Where(part => part is not null)) + " inside";

    /// <summary>
    /// A file whose missing bytes were only not found where FAT's one-run guess looked: "Incomplete", not "Partly lost",
    /// because its other pieces may be intact in free space (the seventh review: "partly lost" beside "not found").
    /// </summary>
    private static bool RecoveryIncomplete(object? tag) => tag is RecoveryEntryTag { State: RecoveryState.Partial, Loss.Guessed: true };

    /// <summary>A state's name as the terminal shows it: the provider's, except "Incomplete" for a guessed run's gap.</summary>
    private static string RecoveryStateName(IDisplayDetails details) => RecoveryIncomplete(details) ? "Incomplete" : details.KindText;

    /// <summary>A tag that says the recovered bytes are not all the item's own (shown in the warning tone).</summary>
    private static bool RecoveryStateWarns(object? tag) => tag is RecoveryEntryTag { DeletedFolder: false } recovery &&
        (recovery.State is RecoveryState.Partial or RecoveryState.Uncertain || recovery.Uncertain && recovery.State is not null);

    /// <summary>Bytes a partly lost or uncertain file reads back as zeros.</summary>
    private static long RecoveryZeroBytes(object? tag) =>
        tag is RecoveryEntryTag recovery ? recovery.ZeroFilled.Sum(range => range.Length) : 0;

    /// <summary>
    /// The panel's keys follow the focused row: Enter shows a file's evidence and opens a volume or folder; on .. only what
    /// works there (F5 when something is marked).
    /// </summary>
    private string RecoveryPanelFooter()
    {
        // "Up", not "Back": Back is the history the 80-column summary counts (the fourth review).
        string search = Active.Location is { } here && RecoverySearchOpen(here) ? (_viKeys ? " : Search" : " G Search") : "";
        if (!Active.TryGetFocused(out var focus) || focus.Kind == EntryKind.Parent)
            return Active.MarkedCount > 0
                ? FitKeys(_width, "F1 Help Enter Up F5 Recover marked R Rescan" + search + " F12 Ops F10 Quit",
                    "F1 Help Enter Up F5 Recover marked R Rescan" + search + " F10 Quit",
                    "F1 Help Enter Up F5 Recover marked R Rescan F10 Quit")
                : FitKeys(_width, "F1 Help Enter Up R Rescan" + search + " F12 Ops F10 Quit",
                    "F1 Help Enter Up R Rescan" + search + " F10 Quit", "F1 Help Enter Up R Rescan F10 Quit");
        if (focus.Has(EntryFlags.Unavailable))
            return focus.Kind == EntryKind.File
                ? FitKeys(_width, "F1 Help Enter Evidence R Rescan" + search + " F12 Ops F10 Quit",
                    "F1 Help Enter Evidence R Rescan F12 Ops F10 Quit", "F1 Help Enter Evidence R Rescan F10 Quit")
                : FitKeys(_width, "F1 Help F3 Evidence R Rescan" + search + " F12 Ops F10 Quit",
                    "F1 Help F3 Evidence R Rescan F12 Ops F10 Quit", "F1 Help F3 Evidence R Rescan F10 Quit");
        return focus.Kind == EntryKind.File
            ? FitKeys(_width, "F1 Help Enter Evidence F3 View F5 Recover R Rescan" + search + " F12 Ops F10 Quit",
                "F1 Help Enter Evidence F3 View F5 Recover R Rescan F12 Ops F10 Quit",
                "F1 Help Enter Evidence F3 View F5 Recover R Rescan F10 Quit")
            : FitKeys(_width, "F1 Help Enter Open F3 Evidence F5 Recover R Rescan" + search + " F12 Ops F10 Quit",
                "F1 Help Enter Open F3 Evidence F5 Recover R Rescan F12 Ops F10 Quit",
                "F1 Help Enter Open F3 Evidence F5 Recover R Rescan F10 Quit");
    }

    /// <summary>
    /// A deleted item's or volume's details as the terminal shows them: FileCat's own words with invariant numbers, and a
    /// volume label, the one part read from the image, quoted and escaped. Joining the provider's text would escape its
    /// own separator too (a LANG=C focus line read "FIXTURE \u{B7} 4 MiB"), and its counts follow the current culture.
    /// </summary>
    private static string RecoveryDetailsText(IDisplayDetails details) => details switch
    {
        RecoveryEntryTag entry => RecoveryNotesText(entry, holds: true),
        // "label" keeps the image's own text apart from FileCat's quoted row names.
        // Composed from the facts in this screen's sizes ("20.0 MiB", as on the volume's page; the provider's is "20 MiB").
        RecoveryVolumeTag { Facts: { } facts } => string.Join(TerminalText.AsciiOnly ? ", " : " · ", new[]
        {
            facts.Origin switch
            {
                VolumeOrigin.Search => "lost partition",
                VolumeOrigin.BackupTable => "only in the backup table",
                _ => facts.DamagedStart ? "first sector damaged" : null,
            },
            facts.Label is { } label ? "label " + TerminalText.NameEvidence(label) : null,
            TerminalText.Bytes(facts.Length),
            Many(facts.Count, facts.WholeFileSystem ? "file" : "deleted item"),
        }.Where(part => part is not null)),
        _ => TerminalText.Evidence(details.DetailsText),
    };

    /// <summary>
    /// A deleted item's notes in the terminal's words: what a folder holds, how much of a file is lost in this screen's
    /// sizes (the scanner's "24 KiB of 40 KiB" sat beside "24.0 KiB" before), then the scanner's other notes, escaped.
    /// </summary>
    private static string RecoveryNotesText(RecoveryEntryTag tag, bool holds)
    {
        var parts = new List<string>();
        if (holds && tag.DeletedInside > 0 && (tag.DeletedFolder || tag.Live && tag.State is null))
            parts.Add($"Holds {Many(tag.DeletedInside, "deleted item")}.");
        string notes = tag.Loss is null ? tag.Reasons : tag.Notes;
        // A guessed run (FAT) did not find the bytes it ran into: they may be intact elsewhere, so they are not called lost.
        string? loss = tag.Loss is { } amount
            ? $"{TerminalText.Bytes(amount.Lost)} of {TerminalText.Bytes(amount.Total)} " + (amount.Guessed
                ? "were not found: the one run FileCat reads " + (amount.InUse && amount.Unreadable
                    ? "continues into space other data uses now and past the end of the volume"
                    : amount.InUse ? "continues into space other data uses now" : "runs past the end of the volume")
                : amount.InUse && amount.Unreadable ? "are in use by other data now or cannot be read"
                : amount.InUse ? "are in use by other data now" : "cannot be read") + "; those bytes are zero-filled."
            : null;
        if (tag.Loss is { Guessed: true })
        {
            // What the run is comes before what it did not find, and the end says FileCat does not look further (the sixth
            // review: "the rest may still be intact" with no next step).
            if (notes.Length > 0) parts.Add(TerminalText.Evidence(notes));
            parts.Add(loss!);
            parts.Add("FileCat does not search free space for a file's other pieces; its free-space search finds only lists of folders' contents.");
        }
        else
        {
            if (loss is not null) parts.Add(loss);
            if (notes.Length > 0) parts.Add(TerminalText.Evidence(notes));
        }
        // A whole file with no notes says why its bytes should be its own (the fifth review), here and in a review's details
        // (the sixth review found it only on the evidence page).
        if (parts.Count == 0 && tag is { State: RecoveryState.Recoverable, Runs.Count: > 0 })
            parts.Add(tag.Runs.All(run => run.State == ExtentState.Free)
                ? "Its space is unallocated now: these should be its own bytes, unless something wrote and freed that space since."
                : tag.Runs.All(run => run.State == ExtentState.Owned) ? "Its space is still allocated to it." : "");
        return string.Join(" ", parts.Where(part => part.Length > 0));
    }

    /// <summary>
    /// A review root's state on one line, first in its details so a 60x18 screen shows it (the sixth review): the state
    /// and, for a file, what will be zero-filled; for a folder or a volume, what it holds.
    /// </summary>
    private static string RecoveryRootSummary(object? details)
    {
        if (details is RecoveryVolumeTag volume)
            return TerminalText.Evidence(volume.KindText) + (RecoveryDetailsText(volume) is { Length: > 0 } facts ? ": " + facts : "");
        if (details is not RecoveryEntryTag tag) return "";
        string kind = TerminalText.Evidence(RecoveryStateName(tag));
        if (tag.DeletedFolder || tag.State is null)
            return kind + (tag.DeletedInside > 0 ? ": holds " + Many(tag.DeletedInside, "deleted item") : "");
        var parts = new List<string>();
        long zeros = tag.ZeroFilled.Sum(range => range.Length);
        if (zeros > 0)
            parts.Add($"{TerminalText.Bytes(zeros)} {(tag.Loss is { Guessed: true } ? "not found" : "lost")}, zero-filled at file offsets " +
                $"0x{tag.ZeroFilled[0].Offset:X}-0x{tag.ZeroFilled[0].Offset + tag.ZeroFilled[0].Length - 1:X}" +
                (tag.ZeroFilled.Count > 1 ? " and " + Many(tag.ZeroFilled.Count - 1, "more range") : ""));
        else if (tag.State == RecoveryState.Uncertain) parts.Add("its start is a guess");
        if (tag.Uncertain) parts.Add("name uncertain");
        return parts.Count == 0 ? kind : kind + ": " + string.Join("; ", parts);
    }

    /// <summary>A recovery review root's notes as its evidence page words them (its state is on the summary line).</summary>
    private static string? RecoveryMemberEvidence(ItemRef member) => member.RecoveryDetails switch
    {
        RecoveryEntryTag tag => RecoveryNotesText(tag, holds: false),
        null => member.RecoveryEvidence is { Length: > 0 } evidence ? TerminalText.Evidence(evidence) : null,
        _ => null,
    };
}
