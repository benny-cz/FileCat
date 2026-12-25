using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Recovery;

namespace FileCat.Terminal;

/// <summary>Disk-image undelete uses the existing read-only provider and reviewed stream-copy executor.</summary>
internal sealed partial class LocalTerminalSession
{
    // l10n: technical (extensions of file names)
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

    /// <summary>Whether R reviews a scan of the focused item, a disk's block device (Linux, terminal gate 1).</summary>
    private bool FocusedDiskDevice([NotNullWhen(true)] out string? device)
    {
        device = OperatingSystem.IsLinux() && Active.Location is { IsFileSystem: true } folder && Active.TryGetFocused(out var node) &&
            node.Kind == EntryKind.File && !node.Has(EntryFlags.Link) && FactsFor(Active, node)?.Type == 'b'
                ? Path.Join(folder.Path, node.Name) : null;
        return device is not null;
    }

    /// <summary>Whether R scans the focused item: an ordinary file in a local folder, with a disk image's extension.</summary>
    private bool FocusedDiskImage(out EntryData image) =>
        Active.TryGetFocused(out image) && Active.Location is { IsFileSystem: true } && image.Kind == EntryKind.File &&
        !image.Has(EntryFlags.Link | EntryFlags.Unavailable | EntryFlags.Offline) &&
        ImageExtensions.Contains(Path.GetExtension(image.Name));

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
            // Through the menu it takes three keys.
            int seconds = CommandLineOn ? 15 : 5;
            if (searched && now - _rescanArmedAt > seconds * 1000)
            {
                _rescanArmedAt = now;
                _status = FitKeys(_width, CommandLineOn ? RecoveryMsg.RescanDropsDeeperSearch(ScanKey, seconds) : RecoveryMsg.RescanDropsGSearch(ScanKey, seconds));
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
            _status = RecoveryProvider.IsDevice(scanned) ? RecoveryMsg.ScanningDiskAgainText : RecoveryMsg.ScanningImageAgainText;
            return;
        }
        // Linux (terminal gate 1): R on a disk's block device, in /dev, reviews a scan of the live disk.
        if (FocusedDiskDevice(out string? device))
        {
            BeginDeviceScan(device);
            return;
        }
        if (!FocusedDiskImage(out var entry))
        {
            _status = FitKeys(_width, RecoveryMsg.FocusImageToScan(ScanKey));
            return;
        }
        string path = Path.Join(Active.Location!.Path, entry.Name);
        // As the desktop does: count the image's volumes off the loop, and open one volume directly (no list of one). The
        // path's refusal and the file's kind are read there too: they stat the path (review round 2, #3).
        int panel = _active;
        var opener = Active.Location;
        var paths = _paths;
        var shown = TerminalEvidence.Name(entry.Name);
        _status = FitKeys(_width, RecoveryMsg.ReadingVolumesOf(shown));
        _ = Task.Run(() =>
        {
            int volumes = 0;
            LocalizedText? problem = null, refused = null;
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
            { problem = ErrorText.ForPeople(ex); }
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                if (refused is not null) _status = refused;
                else if (!ordinary && problem is null)
                    _status = FitKeys(_width, RecoveryMsg.ImageNotOrdinaryFile());
                else if (problem is not null)
                    _status = RecoveryMsg.ImageCannotBeReadText(shown, problem);
                else if (_active != panel || !IsLive(Page.Panels) || !Equals(Active.Location, opener))
                    _status = RecoveryMsg.PanelChangedDuringReadText(ScanKey);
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
                        _status = FitKeys(_width, volumes == 1 ? RecoveryMsg.ReadingDeletedItems() : RecoveryMsg.ReadingDiskVolumes());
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
            _status = FitKeys(_width, RecoveryMsg.ChooseFileWithContent());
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
                throw Fault.New<IOException>(RecoveryMsg.NoRecoveredContentAvailableThisItemText)),
            hex, returnPage, RecoveryMsg.OpeningThisImagesDeletedContentReadText, ViewerSubject.RecoveredContent,
            RecoveryViewerCaution(tag, entry.Size));
    }

    /// <summary>
    /// What the viewer keeps on screen about recovered bytes that are not all the file's own: where the zeros are, or that
    /// its start is a guess. A message would be replaced by the next key's (the third review saw Tab clear it).
    /// </summary>
    private LocalizedText? RecoveryViewerCaution(RecoveryEntryTag? tag, long size)
    {
        if (tag is null) return null;
        long zeros = tag.ZeroFilled.Sum(range => range.Length);
        if (tag.State == RecoveryState.Uncertain && zeros == 0) return FitKeys(_width - 1, RecoveryMsg.UncertainStart());
        if (zeros > 0)
        {
            var where = tag.ZeroFilled.Count == 1
                ? RecoveryMsg.ZeroBytesRangeText(tag.ZeroFilled[0].Offset, tag.ZeroFilled[0].Offset + tag.ZeroFilled[0].Length - 1)
                : RecoveryMsg.ZeroBytesInRangesText(zeros, tag.ZeroFilled.Count);
            // A guessed run's gap was not found rather than lost: its other pieces may be intact (the seventh review).
            if (tag.State == RecoveryState.Uncertain) return FitKeys(_width - 1, RecoveryMsg.UncertainStartAndZeros(where, zeros));
            bool incomplete = RecoveryIncomplete(tag);
            return FitKeys(_width - 1,
            [
                .. (incomplete, tag.Uncertain) switch
                {
                    (true, true) => RecoveryMsg.IncompleteNameUncertain(where),
                    (true, _) => RecoveryMsg.IncompleteZeros(where),
                    (_, true) => RecoveryMsg.PartlyLostNameUncertain(where),
                    _ => RecoveryMsg.PartlyLostZeros(where),
                },
                incomplete ? RecoveryMsg.IncompleteOfSizeText(zeros, size) : RecoveryMsg.PartlyLostOfSizeText(zeros, size),
            ]);
        }
        // A guessed name was only a message before, which Tab or F8 replaced (the fourth review).
        return tag.Uncertain ? FitKeys(_width - 1, RecoveryMsg.NameUncertainCheck()) : null;
    }

    private void OpenRecoveryEvidence(EntryData entry)
    {
        if (Active.Location is not { Scheme: Schemes.Recovery } location || entry.Tag is not IDisplayDetails)
        { _status = RecoveryMsg.ThisDeletedItemRowHasNoText; return; }
        _recoveryEvidence = new RecoveryEvidenceView(location, entry);
        _page = Page.RecoveryEvidence;
        _status = null;
    }

    private void RecoveryEvidenceKey(KeyChord key)
    {
        if (_recoveryEvidence is not { } view || key.Mods != KeyMods.None) return;
        _status = null;
        switch (key.Key)
        {
            case "Escape": _recoveryEvidence = null; _page = Page.Panels; break;
            // The page names F3 and F5 for this very item, so they act on it here too (the review found them silent).
            case "F3" when CanViewRecovered(view.Entry):
                OpenRecoveryContent(view.Location, view.Entry, hex: false, Page.RecoveryEvidence);
                break;
            case "F5" when !view.Entry.Has(EntryFlags.Unavailable):
                if (!Equals(Active.Location, view.Location))
                { _status = RecoveryMsg.PanelMovedAwayFromThisItemText; break; }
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
        frame.PutTitle(RecoveryMsg.EvidenceTitleText(view.Entry.Tag is RecoveryVolumeTag ? EvidenceItem.Volume
            : tag is { Live: true, DeletedFolder: false } ? view.Entry.IsContainer ? EvidenceItem.Folder : EvidenceItem.File
            : EvidenceItem.DeletedItem));
        // The state in its own tone: a whole file in the success tone; bytes not all its own, or none, as a warning.
        var state = RecoveryStateName(evidence);
        frame.Put(1, 0, state, tone: RecoveryStateWarns(view.Entry.Tag) || unavailable
            ? FrameTone.Warning : tag is { State: RecoveryState.Recoverable } ? FrameTone.Success : FrameTone.Target);
        // The item it is about stays on screen while the page scrolls (a volume is FileCat's label, not quoted).
        frame.Put(1, TerminalText.Width(state) + 2, view.Entry.Tag is RecoveryVolumeTag ? TerminalText.Evidence(view.Entry.Name)
            : TerminalText.NameEvidence(view.Entry.Name), limit: Math.Max(1, _width - TerminalText.Width(state) - 2));
        // Every line wraps whole at words, warnings included: a clipped "missing ranges become zero bytes" or "the name is
        // uncertain" would hide what the recovered bytes are (60x18 and 80x24 cut both before).
        var lines = new List<(TerminalLine Text, FrameTone Tone)>();
        var headings = new Dictionary<int, LocalizedText>();
        void AddRow(TextSegments text, FrameTone tone)
        {
            foreach (var line in TerminalText.WordWrap(text, Math.Max(1, _width - 2))) lines.Add((line, tone));
        }
        void Add(LocalizedText text, FrameTone tone) => AddRow(text.ToSegments(), tone);
        void Heading(LocalizedText text)
        {
            headings.Add(lines.Count, text);
            Add(text, FrameTone.Muted);
        }
        // A labelled value wraps under itself, not under its label (a wrapped "deleted.img" read as a label of its own).
        int column = ValueColumn(RecoveryMsg.ImageText, RecoveryMsg.DiskText, RecoveryMsg.VolumeText, RecoveryMsg.PositionText,
            RecoveryMsg.SizeLabelText, RecoveryMsg.LabelText, RecoveryMsg.FoundText, RecoveryMsg.HoldsLabelText, RecoveryMsg.DamageText,
            RecoveryMsg.ItemText, RecoveryMsg.ModifiedText, RecoveryMsg.CreatedText);
        void Labeled(LocalizedText label, LocalizedText value, FrameTone tone)
        {
            bool first = true;
            foreach (var part in TerminalText.WordWrap(value, Math.Max(1, _width - 2 - column)))
            {
                lines.Add((first ? TerminalText.InRow(column - TerminalText.Width(label), label, part) : part.Indent(column), tone));
                first = false;
            }
        }
        // Where it is, part by part: the image or disk on this computer, the volume in it, the item's path inside the volume.
        // One quoted string joining them read as if "deleted items/" were a folder inside the image.
        Heading(RecoveryMsg.SourceHeadingText);
        var location = view.Location;
        if (location.Container is { } source)
            Labeled(source.IsFileSystem ? RecoveryMsg.ImageText : RecoveryMsg.DiskText, TerminalEvidence.Path(source.Path), FrameTone.Default);
        if (view.Entry.Tag is RecoveryVolumeTag volumeTag) AddVolumeEvidence(volumeTag);
        else AddItemEvidence();
        Add(RecoveryMsg.SourceImageNeverChangedByViewingText, FrameTone.Muted);
        // A message takes the line counter's row and keeps the range beside it: a message alone hid that a line was
        // below, the read-only sentence after a closed review (the eleventh review). The longest range sets the room.
        var longest = ArchivesMsg.LinePositionsText(lines.Count, lines.Count, lines.Count);
        // The message as shown, escaped once (H-17): it was drawn as set, so outside text in it reached the screen raw.
        var message = StatusShown;
        bool withRange = message is not null && TerminalText.Width(TerminalText.InRow(2, message, longest).Text) <= _width;
        // The spacer row above the counter holds one more line when that shows the whole page (the ninth review), and
        // when a message has no room for the range, so no line is hidden without a sign.
        int visible = Math.Max(1, lines.Count == _height - 5 && !withRange ? _height - 5 : _height - 6);
        // The heading of the section a line is in: the nearest one above it with no blank line between.
        int SectionOf(int at)
        {
            for (int i = at; i >= 0 && lines[i].Text.Text.Length > 0; i--)
                if (headings.ContainsKey(i)) return i;
            return -1;
        }
        // A page that starts inside a section repeats its heading, "…, continued", on its first row: a hex range
        // without "offsets in the image" or "in the file" above it was ambiguous (the eighth review). The last page
        // then shows one line fewer, so it may start one line later.
        int maxScroll = Math.Max(0, lines.Count - visible);
        if (maxScroll > 0 && SectionOf(maxScroll) is >= 0 and var last && last < maxScroll)
            maxScroll = Math.Min(lines.Count - 1, maxScroll + 1);
        // The last page never starts on the blank row between sections.
        while (maxScroll > 0 && maxScroll < lines.Count - 1 && lines[maxScroll].Text.Text.Length == 0) maxScroll++;
        // The repeated heading of a page that starts at scroll, or -1.
        int StickyAt(int scroll) => scroll > 0 && SectionOf(scroll) is >= 0 and var section && section < scroll ? section : -1;
        // A heading never ends a screen with its lines on the next: "DATA RUNS" over a blank row read as "no runs" (the
        // fifth review). It moves down with them, and Page Down steps by what was shown.
        int ShownFrom(int scroll)
        {
            int count = Math.Min(StickyAt(scroll) >= 0 ? visible - 1 : visible, lines.Count - scroll);
            if (count > 1 && scroll + count < lines.Count && headings.ContainsKey(scroll + count - 1)) count--;
            return Math.Max(1, count);
        }
        // Page Up is Page Down backwards: the previous page ends on the line above this one's top, so no line is
        // skipped (stepping back a whole screen skipped what a repeated heading had pushed down, the ninth review).
        if (view.PageUp)
        {
            view.PageUp = false;
            int target = Math.Min(view.Scroll, maxScroll), start = Math.Max(0, target - visible);
            while (start < target && start + ShownFrom(start) < target) start++;
            while (start + 1 < target && (lines[start].Text.Text.Length == 0 || lines[start].Text.Text.StartsWith(new string(' ', column), StringComparison.Ordinal)))
                start++;
            view.Scroll = start;
        }
        view.Scroll = Math.Clamp(view.Scroll, 0, maxScroll);
        int sticky = StickyAt(view.Scroll);
        int shown = Math.Min(ShownFrom(view.Scroll), lines.Count - view.Scroll);
        view.Page = shown;
        int row = 3;
        if (sticky >= 0) frame.Put(row++, 0, RecoveryMsg.HeadingContinuedText(headings[sticky]), limit: _width, tone: FrameTone.Muted);
        for (int i = view.Scroll; i < view.Scroll + shown; i++)
            frame.Put(row++, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        // A review closed from here says so here (it said so only on the panels, out of sight).
        frame.Put(_height - 2, 0, message is null ? RecoveryMsg.EvidenceLinesText(view.Scroll + 1, view.Scroll + shown, lines.Count)
            : withRange ? TerminalText.InRow(2, message, ArchivesMsg.LinePositionsText(view.Scroll + 1, view.Scroll + shown, lines.Count)) : message,
            tone: FrameTone.Muted);
        var actions = CanViewRecovered(view.Entry) ? RecoveryMsg.EvidenceFileKeysText()
            : unavailable ? RecoveryMsg.EvidenceOnlyKeysText() : RecoveryMsg.EvidenceFolderKeysText();
        // Every evidence page names its keys alike at one width: the words are chosen for the most actions a page has,
        // and Esc keeps one name everywhere (three spellings across pages read as three behaviours, the eleventh review).
        var navigation = FitKeys(_width - 2 - TerminalText.Width(RecoveryMsg.EvidenceFileKeysText()), RecoveryMsg.UpDownPgUpPgDnScrollHome());
        frame.Put(_height - 1, 0, HintRow.SideBySide(2, [navigation, actions]), limit: _width, tone: FrameTone.Accent);

        // A volume of its own page: where it lies in the disk, how large it is, what found it and what it holds.
        void AddVolumeEvidence(RecoveryVolumeTag volume)
        {
            var volumeLocation = _recovery.GetChildLocation(location, view.Entry);
            Labeled(RecoveryMsg.VolumeText, TerminalEvidence.OutsideText(volumeLocation?.Session ?? view.Entry.Name), FrameTone.Default);
            if (volume.Facts is not { } facts)
            {
                lines.Add(("", FrameTone.Default));
                Heading(RecoveryMsg.NotesHeadingText);
                if (RecoveryDetailsText(volume) is { } why) Add(why, FrameTone.Warning);
                Add(RecoveryMsg.FileCatCouldNotReadThisVolumesText, FrameTone.Warning);
                return;
            }
            Labeled(RecoveryMsg.PositionText, RecoveryMsg.OffsetOffset2StartsAtSizeText(facts.Offset, facts.Offset + facts.Length - 1, facts.Offset),
                FrameTone.Default);
            Labeled(RecoveryMsg.SizeLabelText, RecoveryMsg.SizeAndExactText(facts.Length, facts.Length), FrameTone.Default);
            if (facts.Label is { } label) Labeled(RecoveryMsg.LabelText, TerminalEvidence.Name(label), FrameTone.Default);
            Labeled(RecoveryMsg.FoundText, facts.Origin switch
            {
                VolumeOrigin.Table => facts.DamagedStart
                    ? RecoveryMsg.PartitionTableItsFirstSectorDamagedText
                    : RecoveryMsg.PartitionTableText,
                VolumeOrigin.BackupTable => RecoveryMsg.OnlyBackupPartitionTableTableAtText,
                _ => RecoveryMsg.BySearchingNoPartitionTableListsText,
            }, facts.Origin == VolumeOrigin.Table && !facts.DamagedStart ? FrameTone.Default : FrameTone.Warning);
            Labeled(RecoveryMsg.HoldsLabelText, facts.WholeFileSystem ? RecoveryMsg.VolumeFilesText(facts.Count)
                : RecoveryMsg.VolumeDeletedItemsText(facts.Count), FrameTone.Default);
            if (RecoveryInsideCounts(volume.Inside) is { } below)
                Labeled(RecoveryMsg.DamageText, below, FrameTone.Warning);
            lines.Add(("", FrameTone.Default));
            Add(facts.Count == 0 ? RecoveryMsg.NothingRecoverableText : facts.Count == 1 ? RecoveryMsg.RecoverItsOneItemText()
                : RecoveryMsg.RecoverAllItemsText(facts.Count), FrameTone.Default);
        }

        // A deleted file or folder: its place, size and times, the runs its bytes come from, and what FileCat noticed.
        void AddItemEvidence()
        {
            if (location.Session is { } volume)
                Labeled(RecoveryMsg.VolumeText, PlainList(TerminalEvidence.OutsideText(volume),
                    _recovery.FileSystemOf(location) is { } fileSystem ? TerminalEvidence.OutsideText(fileSystem) : null), FrameTone.Default);
            Labeled(RecoveryMsg.ItemText, TerminalEvidence.Path(RecoveryItemPath(location, view.Entry.Name)), FrameTone.Default);
            // What the image's entry records: the size before any review, and its times.
            long size = view.Entry.Size, zeros = RecoveryZeroBytes(view.Entry.Tag);
            if (view.Entry.Kind == EntryKind.File && size >= 0)
                Labeled(RecoveryMsg.SizeLabelText, Fmt.Clauses(size < 1024 ? LocalizedText.Of(MessageArg.Size(size, SizeStyle.Binary))
                    : RecoveryMsg.SizeAndExactText(size, size), zeros > 0 ? RecoveryMsg.ZeroFilledSizeText(zeros) : null),
                    zeros > 0 ? FrameTone.Warning : FrameTone.Default);
            if (view.Entry.ModifiedUtc is { } modified) Labeled(RecoveryMsg.ModifiedText, TerminalText.Code(RecordedTime(modified)), FrameTone.Default);
            if (view.Entry.CreatedUtc is { } created) Labeled(RecoveryMsg.CreatedText, TerminalText.Code(RecordedTime(created)), FrameTone.Default);
            if (view.Entry.ModifiedUtc is not null || view.Entry.CreatedUtc is not null)
                Add(_recovery.FileSystemOf(location) is { } timeSystem && timeSystem.StartsWith("FAT", StringComparison.Ordinal)
                    ? RecoveryMsg.FatRecordsLocalTimeWithNoText
                    : RecoveryMsg.TimesShownThisComputersTimeZoneText, FrameTone.Muted);
            // Where the bytes come from: each run's place in the image and what holds that place now, the evidence behind
            // a state that has no notes of its own.
            if (tag is { } stored && (stored.Runs.Count > 0 || stored.Resident))
            {
                lines.Add(("", FrameTone.Default));
                // A deleted folder's run is where its list of contents starts (the sixth review asked where it is).
                Heading(stored.Resident ? Fmt.Gap(RecoveryMsg.DataHeadingText, RecoveryMsg.StoredInsideEntryText)
                    : view.Entry.IsContainer ? RecoveryMsg.ListOfContentsHeadingText : RecoveryMsg.DataRunsHeadingText);
                // Short enough that a run's line fits whole at 60 columns; the zero ranges below say what reads back as zeros
                // (an overwritten file's runs read back as nothing at all).
                foreach (var run in stored.Runs.Take(8))
                    AddRow(HintRow.SideBySide(2, [run.ImageOffset is { } at ? RecoveryMsg.ByteRangeText(at, at + run.Length - 1) : RecoveryMsg.NoOffsetText,
                        LocalizedText.Of(MessageArg.Size(run.Length, SizeStyle.Binary)), RecoveryMsg.RunHoldsText(run.State)]),
                        run.State is ExtentState.InUse or ExtentState.Unreadable ? FrameTone.Warning : FrameTone.Default);
                if (stored.RunCount > 8) Add(RecoveryMsg.MoreRunsText(stored.RunCount - 8), FrameTone.Default);
                // Past the first cluster a FAT run is FileCat's guess, not a record (the sixth review saw it shown as fact).
                if (stored.RunGuessed && !view.Entry.IsContainer && stored.Runs.Count > 0 && stored.Runs[0].ImageOffset is { } first)
                    Add(stored.Runs.Count == 1 ? RecoveryMsg.FirstClusterOneRunText(first) : RecoveryMsg.FirstClusterMoreRunsText(first), FrameTone.Default);
            }
            lines.Add(("", FrameTone.Default));
            Heading(RecoveryMsg.NotesHeadingText);
            // Notes in the item's own tone: a warning only where its bytes are not all its own (a deleted folder whose list
            // survives is good news, the fourth review). A folder's count is in the guidance below.
            // A folder's note says what it holds; a whole file's, why its bytes should be its own.
            var notes = tag is null ? RecoveryDetailsText(evidence) : RecoveryNotesText(tag, holds: view.Entry.IsContainer);
            bool calm = tag is null or { DeletedFolder: true } or { State: null } or { State: RecoveryState.Recoverable, Uncertain: false };
            if (notes is null) Add(RecoveryMsg.FileCatHasNoFurtherNotesThisText, FrameTone.Muted);
            else Add(notes, calm ? FrameTone.Default : FrameTone.Warning);
            if (tag is null) return;
            if (tag.Uncertain)
                Add(RecoveryMsg.SurvivingNameUncertainVerifyRecoveredBytesText, FrameTone.Warning);
            // Where the zeros are, in the file's own offsets, as the viewer counts them.
            if (tag.ZeroFilled.Count > 0)
            {
                lines.Add(("", FrameTone.Default));
                Heading(RecoveryMsg.ZeroFilledRangesOffsetsFileText);
                foreach (var (offset, length) in tag.ZeroFilled.Take(8))
                    Add(Fmt.Gap(RecoveryMsg.ByteRangeText(offset, offset + length - 1), LocalizedText.Of(MessageArg.Size(length, SizeStyle.Binary))), FrameTone.Warning);
                if (tag.ZeroFilled.Count > 8) Add(ArchivesMsg.AndMoreRangesText(tag.ZeroFilled.Count - 8), FrameTone.Warning);
            }
            lines.Add(("", FrameTone.Default));
            // A folder first: a deleted folder's own state reads "name only", yet F5 recovers what it holds (the fourth
            // review saw "No file content is available" above an F5 that worked).
            if (view.Entry.IsContainer)
            {
                // "No file data", not "no bytes": a FAT folder's list of contents is bytes of its own (the fifth review).
                Add(tag.DeletedInside > 0 ? RecoveryMsg.FolderHoldsDeletedItemsText(tag.DeletedInside) : RecoveryMsg.FolderHoldsNothingText, FrameTone.Default);
                if (RecoveryInsideCounts(tag.Inside) is { } below)
                    Add(RecoveryMsg.OfThoseText(below), FrameTone.Warning);
            }
            else if (unavailable)
                Add(RecoveryMsg.NoFileContentAvailableF3F5Text(), FrameTone.Warning);
            else
                Add(zeros > 0 ? RecoveryMsg.F3ViewsRecoveredBytesWithTheirText()
                    : tag.State == RecoveryState.Uncertain ? RecoveryMsg.F3ViewsBytesFromItsGuessedText()
                    : RecoveryMsg.F3ViewsItsBytesF5ReviewsText(), FrameTone.Default);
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
            _status = ReferenceEquals(_recoverySearchListing, Active) ? RecoveryMsg.SearchRunningText()
                : RecoveryMsg.ImageStillListedText(DeeperSearchKey);
            return;
        }
        var kinds = new List<RecoverySearchKind>();
        if (_recovery.DescribeFreeSpaceSearch(location) is { Searched: false }) kinds.Add(RecoverySearchKind.FreeSpace);
        if (_recovery.DescribeDiskSearch(location) is { Searched: false }) kinds.Add(RecoverySearchKind.Disk);
        if (kinds.Count == 0)
        {
            _status = _recovery.DescribeFreeSpaceSearch(location) is { Searched: true } ? RecoveryMsg.FreeSpaceSearchedText
                : _recovery.DescribeDiskSearch(location) is { Searched: true } ? RecoveryMsg.DiskGapsSearchedText
                : location.Session is null ? RecoveryMsg.NoGapsToSearchText
                : FitKeys(_width, _viKeys || CommandLineOn ? RecoveryMsg.NothingToSearchHere() : RecoveryMsg.NothingForGToSearch());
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
                _status = RecoveryMsg.SearchNotStartedNothingMoreReadText;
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
        { _status = RecoveryMsg.PanelMovedPressAgainText(DeeperSearchKey); return; }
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
        _status = null;
    }

    private void DrawRecoverySearch(TerminalFrame frame)
    {
        if (_recoverySearchView is not { } view) return;
        var kind = view.Kinds[view.Choice];
        frame.PutTitle(RecoveryMsg.SearchTitleText(kind));
        var lines = new List<(TerminalLine Text, FrameTone Tone)>();
        void Add(LocalizedText text, FrameTone tone)
        {
            foreach (var line in TerminalText.WordWrap(text, Math.Max(1, _width - 2))) lines.Add((line, tone));
        }
        if (view.Kinds.Count > 1)
        {
            for (int i = 0; i < view.Kinds.Count; i++)
                lines.Add((TerminalText.InRow(0, i == view.Choice ? "> " : "  ", RecoveryMsg.SearchChoiceText(view.Kinds[i])),
                    i == view.Choice ? FrameTone.Mark : FrameTone.Default));
            lines.Add(("", FrameTone.Default));
        }
        long bytes = 0;
        // What each search reads, said as it is: the partition search checks where partitions start (every megabyte and old
        // cylinder boundary), it does not read every byte (the fifth review).
        if (kind == RecoverySearchKind.Disk && _recovery.DescribeDiskSearch(view.Location) is { } disk)
        {
            bytes = disk.Unpartitioned;
            Add(RecoveryMsg.PartitionSearchReadsText(bytes), FrameTone.Default);
        }
        else if (_recovery.DescribeFreeSpaceSearch(view.Location) is { } free)
        {
            bytes = free.FreeBytes;
            // l10n: technical (the name of a file system)
            Add(RecoveryMsg.FreeSpaceSearchReadsText(bytes, _recovery.FileSystemOf(view.Location) ?? "FAT"), FrameTone.Default);
            if (free.OpenListings > 0)
                Add(free.OpenListings == 1 ? RecoveryMsg.OneListMayGoOnText : RecoveryMsg.ListsMayGoOnText(free.OpenListings), FrameTone.Default);
        }
        lines.Add(("", FrameTone.Default));
        // How long, for this size: a 142 KiB read needs no warning about hours.
        Add(Fmt.Sentences(RecoveryMsg.NothingWrittenToImageText, bytes < 256L * 1024 * 1024 ? RecoveryMsg.SearchTakesMomentText
                : kind == RecoverySearchKind.Disk ? RecoveryMsg.SearchTakesMinutesOrHoursText : RecoveryMsg.SearchTakesMinutesText,
            RecoveryMsg.EscStopsSearchText()), FrameTone.Muted);
        for (int i = 0; i < lines.Count && 2 + i < _height - 1; i++)
            frame.Put(2 + i, 0, lines[i].Text, limit: _width, tone: lines[i].Tone);
        frame.Put(_height - 1, 0, view.Kinds.Count > 1 ? RecoveryMsg.UpDownChooseEnterSearchEscText() : RecoveryMsg.EnterSearchEscCancelText(),
            tone: FrameTone.Accent);
    }

    /// <summary>
    /// The terminal's words where a deeper search could find more (the provider's name the desktop's Tools menu): what G
    /// reads, or that it read it. One panel row at 60 columns holds each.
    /// </summary>
    private LocalizedText RecoverySearchHintText(RecoverySearchHint hint)
    {
        // Each fits one 39-cell panel row at 80 columns, "! " included (the fifth review saw "G sear..." there).
        // In vi mode G is the end: the search is in the palette, : then search (M-47). While letters type, it is in the menu.
        // l10n: technical (what the person types)
        const string typed = ":search";
        var offer = CommandLineOn ? RecoveryMsg.MenuThenGText(MenuChord) : _viKeys ? TerminalText.Code(typed) : RecoveryMsg.GSearchesText();
        var text = hint.Kind switch
        {
            RecoverySearchKind.Disk when hint.Searched => RecoveryMsg.SpaceInNoPartitionSearchedText(hint.Bytes),
            RecoverySearchKind.Disk => RecoveryMsg.SpaceInNoPartitionText(hint.Bytes, offer),
            _ when hint.Searched => RecoveryMsg.FreeSpaceWasSearchedText(hint.Bytes),
            _ when hint.OpenListings > 0 => RecoveryMsg.FreeSpaceMayHoldMoreText(offer),
            _ => RecoveryMsg.FreeSpaceOfferText(hint.Bytes, offer),
        };
        // A finished search is a notice, an available one an offer; neither is a warning (the eighth review).
        _searchNotices.TryAdd(text, hint.Searched);
        return text;
    }

    /// <summary>The key that starts a deeper search: G, or the palette in vi mode, where G is the end (M-47).</summary>
    private LocalizedText DeeperSearchKey => _viKeys && !CommandLineOn ? RecoveryMsg.DeeperSearchInPaletteText()
        : PanelKeyText(new KeyChord("G", KeyMods.None));

    /// <summary>
    /// The notices of a listing that are about a deeper search: false for one that G can run, shown in the accent tone with
    /// "+"; true for one that is finished, shown muted and without "!".
    /// </summary>
    private readonly ConcurrentDictionary<LocalizedText, bool> _searchNotices = new();

    /// <summary>What a finished search found: the bytes it covered and how many more items the level lists now.</summary>
    private LocalizedText RecoverySearchDone(ListingModel listing)
    {
        if (_recoverySearchRun is not { } run || listing.Location is not { } location) return RecoveryMsg.SearchDoneText;
        _recoverySearchRun = null;
        int found = _recovery.ItemCount(location) is { } after && run.Before is { } before ? Math.Max(0, after - before) : -1;
        return run.Kind == RecoverySearchKind.Disk
            ? found switch
            {
                // It checks where partitions start, not every byte: the result says so (the seventh review).
                0 => FitKeys(_width, RecoveryMsg.PartitionSearchNothing(run.Bytes)),
                > 0 => FitKeys(_width, RecoveryMsg.PartitionSearchFound(found, run.Bytes)),
                _ => RecoveryMsg.PartitionSearchDoneText,
            }
            : found switch
            {
                0 => FitKeys(_width, RecoveryMsg.FreeSpaceSearchNothing(run.Bytes)),
                > 0 => FitKeys(_width, RecoveryMsg.FreeSpaceSearchFound(run.Bytes, found)),
                _ => RecoveryMsg.FreeSpaceSearchDoneText,
            };
    }

    /// <summary>
    /// A location as panels show it, escaped. A deleted-items location escapes each name read from the image on its own
    /// and joins them with FileCat's own separator (">" in ASCII): escaping the joined text made it "\u{203A}" in every
    /// ASCII panel, as if it were a look-alike in a name (the fourth review).
    /// </summary>
    private TerminalLine ShownPath(ListingModel listing) => listing.Location is { Scheme: Schemes.Recovery } recovery
        ? RecoveryShownPath(recovery) : listing.Location is { } location ? ShownLocationPath(location, listing.Provider) : "";

    /// <summary>The same as a text, for a message.</summary>
    private LocalizedText ShownPathText(ListingModel listing)
    {
        if (listing.Location is not { Scheme: Schemes.Recovery } recovery) return TerminalEvidence.Escaped(ShownPath(listing).Text);
        var (source, volume, folders) = _recovery.GetDisplayParts(recovery);
        return Fmt.Sentences(TerminalEvidence.Escaped(TerminalText.BarePathEvidence(source)), RecoveryPlace(volume, folders));
    }

    private TerminalLine RecoveryShownPath(Location location)
    {
        var (source, volume, folders) = _recovery.GetDisplayParts(location);
        return TerminalText.InRow(1, TerminalText.BarePathEvidence(source), RecoveryPlace(volume, folders));
    }

    /// <summary>What stands behind the disk's image in a path: FileCat's words for its deleted items, the volume, and the folder.</summary>
    private static LocalizedText RecoveryPlace(LocalizedText? place, IReadOnlyList<string> folders)
    {
        var folder = folders.Count == 0 ? null : TerminalEvidence.Escaped(string.Join('/', folders.Select(TerminalText.Evidence)));
        return place is not null && folder is not null ? RecoveryMsg.DeletedItemsPlaceInFolderText(place, folder)
            : (place ?? folder) is { } one ? RecoveryMsg.DeletedItemsPlaceInText(one) : RecoveryMsg.DeletedItemsPlaceText;
    }

    /// <summary>A recovery review's From: the image quoted, its end kept, then FileCat's words and the folder unquoted.</summary>
    private LocalizedText RecoveryFrom(Location origin, int cells)
    {
        var (source, volume, folders) = _recovery.GetDisplayParts(origin);
        var place = RecoveryPlace(volume, folders);
        int keep = Math.Min(24, cells / 2);
        // The space before the place counts with it.
        place = TerminalText.TailOf(place, Math.Max(4, cells - keep) - 1);
        return Fmt.Sentences(TerminalEvidence.Escaped(QuotedTail(source, cells - 1 - TerminalText.Width(place))), place);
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
        _status = RecoveryMsg.ClosedImagesTabBackItsFolderText;
        return true;
    }

    private static bool CanViewRecovered(in EntryData entry) =>
        entry.Kind == EntryKind.File && !entry.Has(EntryFlags.Unavailable);

    /// <summary>
    /// A time the image's entry records, to its last digit: the wall time on this computer in the fixed form that Properties
    /// has for the exact times of a file as well, because the regional form has no place for parts of a second.
    /// </summary>
    [return: Technical]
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
    private static LocalizedText? RecoveryRowTag(in EntryData entry) => RecoveryStateTag(entry.Tag);

    /// <summary>
    /// The list tag of a deleted item, named as its state is ("Partly lost", "Uncertain"): partly lost, a guessed start, a
    /// guessed name, or a deleted folder (whose files carry their own tags); none for a whole file or a folder that exists.
    /// </summary>
    private static LocalizedText? RecoveryStateTag(object? tag) => tag switch
    {
        RecoveryVolumeTag { Facts: null } => RecoveryMsg.RowTagText(RecoveredTag.UnknownFileSystem),
        RecoveryVolumeTag volume => DisplayMsg.InBracketsText(volume.FileSystem),
        // Everything in a deleted-items list is deleted unless tagged otherwise: "[deleted]" on one folder implied that
        // untagged files were not (the fifth review).
        RecoveryEntryTag { DeletedFolder: false } recovery => recovery.State switch
        {
            RecoveryState.Partial => RecoveryMsg.RowTagText((RecoveryIncomplete(recovery), recovery.Uncertain) switch
            {
                (true, true) => RecoveredTag.IncompleteNameUncertain,
                (true, _) => RecoveredTag.Incomplete,
                (_, true) => RecoveredTag.PartlyLostNameUncertain,
                _ => RecoveredTag.PartlyLost,
            }),
            RecoveryState.Uncertain => RecoveryMsg.RowTagText(recovery.Uncertain ? RecoveredTag.UncertainNameUncertain : RecoveredTag.Uncertain),
            RecoveryState.Recoverable when recovery.Uncertain => RecoveryMsg.RowTagText(RecoveredTag.NameUncertain),
            RecoveryState.Overwritten => RecoveryMsg.RowTagText(RecoveredTag.Overwritten),
            RecoveryState.NameOnly => RecoveryMsg.RowTagText(RecoveredTag.NameOnly),
            _ => recovery.Live ? RecoveryMsg.RowTagText(RecoveredTag.NotDeleted) : null,
        },
        _ => null,
    };

    /// <summary>
    /// A review root's state in its row: uncertain, how much is lost, a guessed name, a deleted folder, and the partly lost
    /// and uncertain files inside a folder or volume, so the row that holds the damage says so.
    /// </summary>
    private static LocalizedText? RecoveryRootState(object? details)
    {
        var parts = new List<LocalizedText>();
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
                parts.Add(RecoveryMsg.RootStateWordText(RecoveredState.NotDeleted));
                inside = live.Inside;
                break;
            case RecoveryEntryTag tag:
                long zeros = tag.ZeroFilled.Sum(range => range.Length);
                if (tag.State == RecoveryState.Uncertain) parts.Add(RecoveryMsg.RootStateWordText(RecoveredState.Uncertain));
                // Bytes a guessed run (FAT) found in use were not found, not lost: they may be intact elsewhere.
                if (zeros > 0) parts.Add(RecoveryMsg.BytesGoneSizeText(tag.Loss is { Guessed: true } ? BytesGone.NotFound : BytesGone.Lost, zeros));
                else if (tag.State == RecoveryState.Partial)
                    parts.Add(RecoveryMsg.RootStateWordText(RecoveryIncomplete(tag) ? RecoveredState.Incomplete : RecoveredState.PartlyLost));
                if (tag.Uncertain) parts.Add(RecoveryMsg.RootStateWordText(RecoveredState.NameUncertain));
                break;
        }
        if (RecoveryInsideText(inside) is { } below) parts.Add(below);
        return parts.Count == 0 ? null : DisplayMsg.InBracketsText(Fmt.List(parts, ListKind.Plain));
    }

    /// <summary>Whether a volume or a folder among a review's roots holds files that will not come back whole.</summary>
    private static bool RecoveryHoldsDamage(object? details) => (details switch
    {
        RecoveryVolumeTag volume => volume.Inside,
        RecoveryEntryTag tag when tag.DeletedFolder || tag.State is null => tag.Inside,
        _ => default,
    }) is { Partial: > 0 } or { Incomplete: > 0 } or { Uncertain: > 0 };

    /// <summary>"2 partly lost, 1 uncertain inside", or nothing.</summary>
    internal static LocalizedText? RecoveryInsideText(RecoveryInside inside) =>
        RecoveryInsideCounts(inside) is { } counts ? RecoveryMsg.CountsInsideText(counts) : null;

    /// <summary>"2 partly lost, 1 uncertain", or nothing.</summary>
    internal static LocalizedText? RecoveryInsideCounts(RecoveryInside inside) => inside is { Partial: 0, Incomplete: 0, Uncertain: 0 } ? null
        : PlainList(inside.Partial == 0 ? null : RecoveryMsg.PartlyLostCountText(inside.Partial),
            inside.Incomplete == 0 ? null : RecoveryMsg.IncompleteCountText(inside.Incomplete),
            inside.Uncertain == 0 ? null : ArchivesMsg.CountUncertainText(inside.Uncertain));

    /// <summary>
    /// A file whose missing bytes were only not found where FAT's one-run guess looked: "Incomplete", not "Partly lost",
    /// because its other pieces may be intact in free space (the seventh review: "partly lost" beside "not found").
    /// </summary>
    private static bool RecoveryIncomplete(object? tag) => tag is RecoveryEntryTag { State: RecoveryState.Partial, Loss.Guessed: true };

    /// <summary>A state's name as the terminal shows it: the provider's, except "Incomplete" for a guessed run's gap.</summary>
    private static LocalizedText RecoveryStateName(IDisplayDetails details) => RecoveryIncomplete(details) ? RecoveryMsg.IncompleteText
        : details is RecoveryVolumeTag volume ? volume.FileSystem : LocalizedText.Rendered(details.KindText);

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
    private TextSegments RecoveryPanelKeys()
    {
        // "Up", not "Back": Back is the history the 80-column summary counts (the fourth review).
        bool top = !Active.TryGetFocused(out var focus) || focus.Kind == EntryKind.Parent, file = focus.Kind == EntryKind.File;
        var start = top ? RecoveryMsg.PanelUpKeysText()
            : focus.Has(EntryFlags.Unavailable) ? file ? RecoveryMsg.PanelNameOnlyKeysText() : RecoveryMsg.PanelUnknownVolumeKeysText()
            : file ? RecoveryMsg.PanelDeletedFileKeysText() : RecoveryMsg.PanelDeletedFolderKeysText();
        var marked = top && Active.MarkedCount > 0 ? RecoveryMsg.PanelRecoverMarkedKeyText() : null;
        var search = Active.Location is { } here && RecoverySearchOpen(here)
            ? RecoveryMsg.PanelSearchKeyText(new KeyChord(_viKeys ? ":" : "G", KeyMods.None)) : null;
        TextSegments Row(LocalizedText? middle, LocalizedText? operations) => HintRow.SideBySide(1,
            [start, marked, RecoveryMsg.PanelRescanKeyText(), middle, operations, RecoveryMsg.PanelQuitKeyText()]);
        var ops = RecoveryMsg.PanelOpsKeyText();
        // At the top the search stays longer than Operations; on an item, whose own keys come first, it is the first to go.
        return FitPanelKeys(_width, [Row(search, ops), top ? Row(search, null) : Row(null, ops), Row(null, null)], refreshes: false);
    }

    /// <summary>
    /// A deleted item's or volume's details as the terminal shows them: FileCat's own words with invariant numbers, and a
    /// volume label, the one part read from the image, quoted and escaped. Joining the provider's text would escape its
    /// own separator too (a LANG=C focus line read "FIXTURE \u{B7} 4 MiB"), and its counts follow the current culture.
    /// </summary>
    private static LocalizedText? RecoveryDetailsText(IDisplayDetails details)
    {
        switch (details)
        {
            case RecoveryEntryTag entry: return RecoveryNotesText(entry, holds: true);
            case RecoveryVolumeTag { Facts: { } facts }:
                // "label" keeps the image's own text apart from FileCat's quoted row names.
                // Composed from the facts in this screen's sizes ("20.0 MiB", as on the volume's page; the provider's is "20 MiB").
                LocalizedText?[] parts =
                [
                    facts.Origin switch
                    {
                        VolumeOrigin.Search => RecoveryMsg.LostPartitionText,
                        VolumeOrigin.BackupTable => RecoveryMsg.OnlyInBackupTableText,
                        _ => facts.DamagedStart ? RecoveryMsg.FirstSectorDamagedText : null,
                    },
                    facts.Label is { } label ? RecoveryMsg.VolumeLabelIsText(TerminalEvidence.Name(label)) : null,
                    LocalizedText.Of(MessageArg.Size(facts.Length, SizeStyle.Binary)),
                    facts.WholeFileSystem ? RecoveryMsg.VolumeFileCountText(facts.Count) : RecoveryMsg.VolumeDeletedItemsText(facts.Count),
                ];
                return TerminalText.AsciiOnly ? PlainList(parts) : Fmt.Parts(parts);
            case RecoveryVolumeTag volume: return volume.Details.ToString() is { Length: > 0 } ? volume.Details : null;
            default: return details.DetailsText is { Length: > 0 } text ? TerminalEvidence.Finished(text) : null;
        }
    }

    /// <summary>
    /// A deleted item's notes in the terminal's words: what a folder holds, how much of a file is lost in this screen's
    /// sizes (the scanner's "24 KiB of 40 KiB" sat beside "24.0 KiB" before), then the scanner's other notes, escaped.
    /// </summary>
    private static LocalizedText? RecoveryNotesText(RecoveryEntryTag tag, bool holds)
    {
        var parts = new List<LocalizedText>();
        if (holds && tag.DeletedInside > 0 && (tag.DeletedFolder || tag.Live && tag.State is null))
            parts.Add(RecoveryMsg.HoldsItemsText(tag.DeletedInside));
        var notes = tag.Loss is null ? tag.Reasons : tag.Notes;
        bool noted = notes.ToString().Length > 0;
        // A guessed run (FAT) did not find the bytes it ran into: they may be intact elsewhere, so they are not called lost.
        var loss = tag.Loss is { } amount ? RecoveryMsg.LostBytesText((amount.Guessed, amount.InUse, amount.Unreadable) switch
        {
            (true, true, true) => LostBytesCause.NotFoundInUseAndPastEnd,
            (true, true, _) => LostBytesCause.NotFoundInUse,
            (true, _, _) => LostBytesCause.NotFoundPastEnd,
            (_, true, true) => LostBytesCause.InUseOrUnreadable,
            (_, true, _) => LostBytesCause.InUse,
            _ => LostBytesCause.Unreadable,
        }, amount.Lost, amount.Total) : null;
        if (tag.Loss is { Guessed: true })
        {
            // What the run is comes before what it did not find, and the end says FileCat does not look further (the sixth
            // review: "the rest may still be intact" with no next step).
            if (noted) parts.Add(notes);
            parts.Add(loss!);
            parts.Add(RecoveryMsg.FileCatDoesNotSearchFreeSpaceText);
        }
        else
        {
            if (loss is not null) parts.Add(loss);
            if (noted) parts.Add(notes);
        }
        // A whole file with no notes says why its bytes should be its own (the fifth review), here and in a review's details
        // (the sixth review found it only on the evidence page).
        if (parts.Count == 0 && tag is { State: RecoveryState.Recoverable, Runs.Count: > 0 })
        {
            if (tag.Runs.All(run => run.State == ExtentState.Free)) return RecoveryMsg.ItsSpaceUnallocatedNowTheseShouldText;
            if (tag.Runs.All(run => run.State == ExtentState.Owned)) return RecoveryMsg.ItsSpaceStillAllocatedToItText;
        }
        return parts.Count == 0 ? null : Fmt.Sentences([.. parts]);
    }

    /// <summary>
    /// A review root's state on one line, first in its details so a 60x18 screen shows it (the sixth review): the state
    /// and, for a file, what will be zero-filled; for a folder or a volume, what it holds.
    /// </summary>
    private static LocalizedText? RecoveryRootSummary(object? details)
    {
        if (details is RecoveryVolumeTag volume) return With(volume.FileSystem, RecoveryDetailsText(volume));
        if (details is not RecoveryEntryTag tag) return null;
        var kind = RecoveryStateName(tag);
        if (tag.DeletedFolder || tag.State is null)
            return With(kind, tag.DeletedInside > 0 ? SessionMsg.HoldsDeletedItemsText(tag.DeletedInside) : null);
        var parts = new List<LocalizedText>();
        long zeros = tag.ZeroFilled.Sum(range => range.Length);
        if (zeros > 0)
        {
            var gone = tag.Loss is { Guessed: true } ? BytesGone.NotFound : BytesGone.Lost;
            long first = tag.ZeroFilled[0].Offset, last = first + tag.ZeroFilled[0].Length - 1;
            parts.Add(tag.ZeroFilled.Count > 1 ? RecoveryMsg.ZeroFilledAtAndMoreText(gone, zeros, first, last, tag.ZeroFilled.Count - 1)
                : RecoveryMsg.ZeroFilledAtText(gone, zeros, first, last));
        }
        else if (tag.State == RecoveryState.Uncertain) parts.Add(RecoveryMsg.ItsStartGuessText);
        if (tag.Uncertain) parts.Add(RecoveryMsg.NameUncertainText);
        return With(kind, parts.Count == 0 ? null : Fmt.Clauses([.. parts]));

        static LocalizedText With(LocalizedText kind, LocalizedText? facts) => facts is null ? kind : Fmt.LabelValue(kind, facts);
    }

    /// <summary>A recovery review root's notes as its evidence page words them (its state is on the summary line).</summary>
    private static LocalizedText? RecoveryMemberEvidence(ItemRef member) => member.RecoveryDetails switch
    {
        RecoveryEntryTag tag => RecoveryNotesText(tag, holds: false),
        null => member.RecoveryEvidence is { Length: > 0 } evidence ? TerminalEvidence.Finished(evidence) : null,
        _ => null,
    };
}
