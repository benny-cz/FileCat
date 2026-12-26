using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Resources;
using FileCat.Core.Threading;
using FileCat.Recovery;

namespace FileCat.Terminal;

/// <summary>
/// ls -lF facts for the rows on screen (type marker, mode, owner, link target), read in batches on the device's I/O lane,
/// never on the terminal loop; and following a symbolic link to where it points.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private readonly Dictionary<(int Generation, string Path), TerminalEntryFacts?> _facts = new();
    private readonly List<(int Generation, string Path)> _factsWanted = [];

    /// <summary>For tests: asks for the facts of <paramref name="path"/>, as a listed row does.</summary>
    internal void WantFactsForTests(string path) => _factsWanted.Add((0, path));

    /// <summary>For tests: whether the facts asked for by <see cref="WantFactsForTests"/> were read.</summary>
    internal bool FactsReadForTests(string path) => _facts.ContainsKey((0, path));

    /// <summary>For tests: the device I/O lanes, which a test can keep busy to see what waits on them.</summary>
    internal DeviceIoScheduler IoForTests => _io;

    /// <summary>
    /// How long a batch of facts, or one link's target, may take before its answer is given up (review round 2, #2): a
    /// stat that a stalled mount never answers keeps a worker of its lane, never the facts that come after it.
    /// </summary>
    internal TimeSpan FactsDeadline { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>Where a link leads: whether its target is missing, and whether it is a folder. Tests can hold it.</summary>
    internal Func<string, (bool Missing, bool Directory)> LinkTargetReader { get; set; } = TerminalEntryFacts.TargetState;

    /// <summary>
    /// The lane link targets are read on: apart from every listing's lane, one per mount of the target, keyed by its full,
    /// normalized path ("/home/u/../../mnt/nas/f" is on /mnt/nas; review round 4, #11).
    /// </summary>
    [return: Technical]
    internal static string LinkTargetLane(string target) => "link-target:" + LaneMount(NormalizedTarget(target));

    private static string NormalizedTarget(string target)
    {
        try { return Path.GetFullPath(target); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return target; }
    }

    /// <summary>Link-target lanes where a read passed its deadline and still runs, with the reads skipped meanwhile, which
    /// start when the lane frees (review round 4, #11).</summary>
    private readonly Dictionary<string, List<Action>> _hungTargetLanes = new(StringComparer.Ordinal);

    /// <summary>For tests: whether a link target's read passed its deadline and holds its lane.</summary>
    internal bool TargetLaneHeldForTests => _hungTargetLanes.Count > 0;

    /// <summary>
    /// For tests: whether no row's facts are wanted or being read. A frame drawn while they are read asks for them again, so
    /// the same rows may be read twice.
    /// </summary>
    internal bool FactsSettledForTests => _factsWanted.Count == 0 && !_factsLanes.Values.Any(lane => lane.Reading);

    /// <summary>The lane a folder's facts are read on: the terminal's own, one per mount (review round 3, M4).</summary>
    [return: Technical]
    internal static string FactsLane(string path) => "facts:" + LaneMount(path);

    /// <summary>
    /// Per facts lane: whether a batch reads there, when one may start again after one ran past its deadline (by
    /// <see cref="Clock"/>), and the next wait. One mount that stopped answering delays only its own facts (review round 4,
    /// #11).
    /// </summary>
    private readonly Dictionary<string, (bool Reading, long RetryAt, long Backoff)> _factsLanes = new(StringComparer.Ordinal);

    /// <summary>The cached facts of a listed local item, or null while they are read (the request is queued).</summary>
    private TerminalEntryFacts? FactsFor(ListingModel listing, in EntryData entry)
    {
        if (entry.Kind is not (EntryKind.File or EntryKind.Directory) || listing.Location is not { IsFileSystem: true } location ||
            InArchive(listing))
            return null;
        var key = (listing.Generation, Path.Join(location.Path, entry.Name));
        if (_facts.TryGetValue(key, out var facts)) return facts;
        if (_factsWanted.Count < 256 && !_factsWanted.Contains(key)) _factsWanted.Add(key);
        return null;
    }

    /// <summary>Read what the last frame wanted in one batch, then redraw. A vanished or unreadable item stays without facts.</summary>
    private void ReadWantedFacts()
    {
        if (_factsWanted.Count == 0 || _disposed) return;
        if (_facts.Count > 8192) _facts.Clear();
        long now = Clock();
        // One batch per mount, on that mount's lane: a stopped mount's rows never hold a healthy one's, nor leave another
        // worker hung on the healthy mount's lane (review round 4, #11).
        foreach (var group in _factsWanted.GroupBy(key => FactsLane(key.Path)).ToList())
        {
            (bool Reading, long RetryAt, long Backoff) lane = _factsLanes.TryGetValue(group.Key, out var state) ? state : (false, 0L, 1000L);
            if (lane.Reading || now < lane.RetryAt) continue;
            var batch = group.ToArray();
            _factsWanted.RemoveAll(key => FactsLane(key.Path) == group.Key);
            _factsLanes[group.Key] = (true, lane.RetryAt, lane.Backoff);
            _ = ReadFactsAsync(batch, group.Key);
        }
    }

    private async Task ReadFactsAsync((int Generation, string Path)[] batch, string lane)
    {
        // A read-only batch is not waited for past its deadline, and what it read by then is kept (review round 3, L5): the
        // items it did not reach stay unread, so a later frame asks for them again, after a wait that grows while the lane
        // keeps not answering. A slow mount gets its facts late; a stopped one is not asked again at every frame.
        var read = new TerminalEntryFacts?[batch.Length];
        int done = 0;
        bool late = false;
        using var deadline = new CancellationTokenSource(FactsDeadline);
        try
        {
            await _io.Run(lane, IoPriority.Interactive, ct =>
            {
                for (int i = 0; i < batch.Length && !ct.IsCancellationRequested; i++)
                {
                    read[i] = TerminalEntryFacts.Read(batch[i].Path);
                    Volatile.Write(ref done, i + 1);
                }
            }, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { late = true; }
        int readCount = Volatile.Read(ref done);
        _owner.TryPost(() =>
        {
            (bool Reading, long RetryAt, long Backoff) state = _factsLanes.TryGetValue(lane, out var known) ? known : (false, 0L, 1000L);
            _factsLanes[lane] = late ? (false, Clock() + state.Backoff, Math.Min(state.Backoff * 2, 30_000)) : (false, 0L, 1000L);
            if (_disposed) return;
            for (int i = 0; i < readCount; i++)
            {
                _facts[batch[i]] = read[i];
                if (read[i] is { LinkTarget: { } target } link) _ = ReadLinkTargetAsync(batch[i], link, target);
            }
            Changed?.Invoke();
        });
    }

    /// <summary>
    /// Where a link leads (missing, or a folder), read after its facts on the target's own lane, with a deadline (review
    /// round 2, #2): a link into a mount that stopped answering holds a worker of that lane only, never the listing's lane
    /// nor the facts batch. Until the answer lands, or when it never does, the link is drawn as a link.
    /// </summary>
    private async Task ReadLinkTargetAsync((int Generation, string Path) key, TerminalEntryFacts facts, string target)
    {
        string full = NormalizedTarget(Path.IsPathRooted(target) ? target : Path.Join(Path.GetDirectoryName(key.Path), target));
        string lane = LinkTargetLane(full);
        // While a read on this target mount is past its deadline and still running, no other starts there: each would hold
        // another of the lane's workers (review round 3, M4). The link is drawn as a link meanwhile, and its read starts when
        // the lane frees (review round 4, #11).
        if (_hungTargetLanes.TryGetValue(lane, out var skipped)) { skipped.Add(() => _ = ReadLinkTargetAsync(key, facts, target)); return; }
        var reader = LinkTargetReader;
        (bool Missing, bool Directory) state;
        int started = 0, finished = 0;
        using var deadline = new CancellationTokenSource(FactsDeadline);
        try
        {
            state = await _io.Run(lane, IoPriority.Interactive, _ =>
            {
                Volatile.Write(ref started, 1);
                try { return reader(full); }
                finally
                {
                    Volatile.Write(ref finished, 1);
                    _owner.TryPost(() =>
                    {
                        if (!_hungTargetLanes.Remove(lane, out var waiting) || _disposed) return;
                        foreach (var read in waiting) read();
                    });
                }
            }, deadline.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (Volatile.Read(ref started) == 1 && Volatile.Read(ref finished) == 0)
                _owner.TryPost(() => { if (Volatile.Read(ref finished) == 0) _hungTargetLanes.TryAdd(lane, []); });
            return;
        }
        _owner.TryPost(() =>
        {
            // Only onto the very facts it was read for: a later generation, or facts read again, has its own reads.
            if (_disposed || !_facts.TryGetValue(key, out var current) || !ReferenceEquals(current, facts)) return;
            _facts[key] = facts with { TargetMissing = state.Missing, TargetIsDirectory = state.Directory };
            Changed?.Invoke();
        });
    }

    /// <summary>ls -F's marker for a row: from its facts when read, otherwise from what the listing knows.</summary>
    private string MarkerFor(ListingModel listing, in EntryData entry)
    {
        if (entry.Kind == EntryKind.Parent) return "/";
        if (FactsFor(listing, entry) is { } facts) return facts.Marker;
        return entry.Has(EntryFlags.Link) ? "@" : entry.Kind == EntryKind.Directory ? "/" : "";
    }

    /// <summary>A size for the Size column: bytes below 1000, then one decimal under 10 (1.2K) and whole units above.</summary>
    [return: Technical]
    private static string ShortSize(in EntryData entry)
    {
        if (entry.Kind == EntryKind.Parent) return "<UP>";
        if (entry.Tag is RecoveryVolumeTag { Facts: { } facts }) return ShortBytes(facts.Length);
        if (entry.Kind == EntryKind.Directory && !entry.Has(EntryFlags.SizeComputed)) return "<DIR>";
        if (entry.Size < 0) return "?";
        return ShortBytes(entry.Size);
    }

    /// <summary>The letters after the numbers of <see cref="ShortBytes"/>, from a thousand bytes on.</summary>
    [Technical]
    private const string SizeUnits = "KMGTPE";

    /// <summary>A size as the panel's Size column writes it, ls -h style: "60", "40K", "4.0M".</summary>
    [return: Technical]
    private static string ShortBytes(long size)
    {
        double value = size;
        if (value < 1000) return size.ToString(CultureInfo.InvariantCulture);
        int unit = -1;
        while (value >= 1000 && unit < SizeUnits.Length - 1) { value /= 1024; unit++; }
        string number = value < 10 ? value.ToString("0.0", CultureInfo.InvariantCulture) : Math.Round(value).ToString(CultureInfo.InvariantCulture);
        return number + SizeUnits[unit];
    }

    /// <summary>ls's time column in local time: month, day and time within half a year, otherwise month, day and year.</summary>
    [return: Technical]
    private static string ShortTime(in EntryData entry)
    {
        if (entry.ModifiedUtc is not { } utc) return "";
        var local = utc.ToLocalTime();
        var age = DateTime.Now - local;
        return age >= TimeSpan.Zero && age < TimeSpan.FromDays(182)
            ? local.ToString("MMM dd HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("MMM dd  yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>One line about the focused item: size, time, mode and owner, and a link's target.</summary>
    private TerminalLine FocusedSummary(in EntryData entry)
    {
        if (entry.Kind == EntryKind.Parent) return ParentRowSummary();
        if (Active.Location is { Scheme: Schemes.Recovery } && entry.Tag is IDisplayDetails recovery) return DeletedItemSummary(entry, recovery);
        var facts = FactsFor(Active, entry);
        // A normalization twin shows its code points and names its form (M-66).
        bool twin = IsNormalizationTwin(Active, entry.Name);
        // The detail line names the item readably: where the terminal draws ambiguous characters wide, lists escape them,
        // and this line shows them, counted as two cells (M-66).
        var name = TerminalEvidence.Name(entry.Name, twin, readable: true);
        if (twin) name = SessionMsg.NameAndFormText(name, TerminalText.NormalizationFormName(entry.Name));
        var time = SummaryTime(entry.ModifiedUtc);
        string mode = facts is null ? "" : facts.Owner.Length > 0 ? facts.ModeText + " " + TerminalText.Evidence(facts.Owner) : facts.ModeText;
        if (facts?.LinkTarget is { } target)
            return TerminalText.InRow(3, TerminalText.InRow(2, SessionMsg.LinkAndTargetText(name, TerminalEvidence.Path(target)), time, mode),
                SessionMsg.EnterFollowsFocusedLinkText());
        if (entry.IsContainer || entry.Has(EntryFlags.Container))
            return TerminalText.InRow(2, SessionMsg.EnterOpensNameText(name), time, mode);
        var size = entry.Size < 0 ? SessionMsg.SizeUnknownText
            : entry.Size < 1000 ? LocalizedText.Of(MessageArg.Size(entry.Size, SizeStyle.Binary))
            : SessionMsg.ShortAndExactSizeText(ShortSize(entry), entry.Size);
        var summary = TerminalText.InRow(2, name, size, time, mode);
        // A disk image's facts come first and what R does on it last (L-34): leading with the hint pushed the mode and owner
        // off the row. Help names R on images too.
        return Active.Location is { IsFileSystem: true } && ImageExtensions.Contains(Path.GetExtension(entry.Name))
            ? TerminalText.InRow(3, summary, SessionMsg.KeyScansForDeletedItemsText(PanelKeyText(new KeyChord("R", KeyMods.None))))
            : summary;
    }

    /// <summary>What Enter does on the row "..".</summary>
    private LocalizedText ParentRowSummary()
    {
        if (Active.Location is not { Scheme: Schemes.Recovery } here) return SessionMsg.EnterParentFolderText();
        // In a deleted-items list the footer's "Enter Up" names the same key the same way (the fifth review).
        if (here.Path.Length > 0) return SessionMsg.EnterUpToParentFolderText();
        // At a one-volume image's top, .. leaves the deleted items for the folder that holds the image.
        if (_recovery.GetParent(here) is not { IsFileSystem: true }) return SessionMsg.EnterUpToVolumesText();
        return ImageTabClosable() ? FitKeys(_width, SessionMsg.EnterUpClosesTab()) : SessionMsg.EnterUpToImageFolderText();
    }

    /// <summary>
    /// A deleted file's state and size (and how much of it is lost) show before any review; panels this narrow have no Size
    /// column. The name gives way in its middle so the amount is never the part cut off, and the recorded time only shows when
    /// it fits. A file's notes stay on its evidence page; a folder or volume shows what it holds.
    /// </summary>
    private TerminalLine DeletedItemSummary(in EntryData entry, IDisplayDetails details)
    {
        var rest = TerminalText.InRow(2, StateOfDeleted(details), AmountOfDeleted(entry, details));
        // "Volume 1" is FileCat's label for a volume, not a name read from the image: it is not quoted.
        string name = entry.Tag is RecoveryVolumeTag ? TerminalText.Evidence(entry.Name) : TerminalText.NameEvidence(entry.Name);
        var whole = TerminalText.InRow(2, name, rest, SummaryTime(entry.ModifiedUtc));
        if (TerminalText.Width(whole.Text) <= _width) return whole;
        int room = _width - 2 - TerminalText.Width(rest.Text);
        return TerminalText.InRow(2, TerminalText.NameCell(name, Math.Max(12, room)), rest);
    }

    /// <summary>
    /// How large a deleted file is, and how much of it is lost. A folder says what it holds (deleted or not), then the damage
    /// below it; a volume gives its facts.
    /// </summary>
    private static LocalizedText? AmountOfDeleted(in EntryData entry, IDisplayDetails details)
    {
        if (entry.Kind == EntryKind.File && entry.Size >= 0)
        {
            long zeros = RecoveryZeroBytes(entry.Tag);
            // Bytes a guessed run (FAT) found in use were not found, not lost: if the file was stored in pieces they may be
            // intact in free space, as a fixture's frag-a.bin is (the fifth review).
            return zeros == 0 ? LocalizedText.Of(MessageArg.Size(entry.Size, SizeStyle.Binary))
                : entry.Tag is RecoveryEntryTag { Loss.Guessed: true } ? SessionMsg.NotFoundOfSizeText(zeros, entry.Size)
                : SessionMsg.LostOfSizeText(zeros, entry.Size);
        }
        if (entry.Tag is RecoveryEntryTag folder)
            return Fmt.Clauses(folder.DeletedInside > 0 ? SessionMsg.HoldsDeletedItemsText(folder.DeletedInside) : null,
                RecoveryInsideText(folder.Inside));
        return entry.IsContainer ? RecoveryDetailsText(details) : null;
    }

    /// <summary>A deleted item's state as the lists tag it ("[partly lost]"), or a volume's file system.</summary>
    private static LocalizedText? StateOfDeleted(IDisplayDetails details)
    {
        if (details is RecoveryVolumeTag volume) return SessionMsg.VolumeFileSystemText(TerminalText.Evidence(volume.FileSystem));
        return details is not RecoveryEntryTag tag ? null
            : tag.DeletedFolder ? Named(DeletedItemState.DeletedFolder)
            : tag.State is null ? tag.Live ? Named(DeletedItemState.NotDeleted) : null
            : Named(tag.State switch
            {
                RecoveryState.Recoverable => DeletedItemState.Recoverable,
                RecoveryState.Uncertain => DeletedItemState.Uncertain,
                RecoveryState.Partial => RecoveryIncomplete(tag) ? DeletedItemState.Incomplete : DeletedItemState.PartlyLost,
                RecoveryState.Overwritten => DeletedItemState.Overwritten,
                _ => DeletedItemState.NameOnly,
            });

        static LocalizedText Named(DeletedItemState state) => SessionMsg.StateOfDeletedItemText(state);
    }

    /// <summary>When an item was last changed, to the minute; nothing where that is not recorded.</summary>
    private static LocalizedText? SummaryTime(DateTime? utc) =>
        utc is { } at ? LocalizedText.Of(MessageArg.DateAndTime(at.ToLocalTime(), DateStyle.RegionalMinutes)) : null;

    /// <summary>
    /// Enter on a symbolic link opens where it points, resolved off the terminal loop: a folder link opens the real folder,
    /// a file link opens the file's real folder with the file focused. The resolved path contains no link.
    /// </summary>
    private void FollowLink(Location here, EntryData entry)
    {
        string path = Path.Join(here.Path, entry.Name);
        var origin = Active;
        int generation = origin.Generation;
        var asNow = PanelAsNow();
        string name = entry.Name;
        _status = FollowingLink(name);
        var paths = _paths;
        var hold = HoldFollowForTests;
        bool Current() => asNow() && ReferenceEquals(origin, Active) && origin.Generation == generation;
        void Say(LocalizedText shown) { _status = shown; Changed?.Invoke(); }
        bool Gone()
        {
            if (_disposed) return true;
            if (Current()) return false;
            // The panel changed meanwhile: nothing is followed, and the status says so instead of "Following…" (L-38).
            if (_status == FollowingLink(name))
                Say(SessionMsg.LinkFollowingSupersededText(TerminalEvidence.Name(name)));
            return true;
        }
        LocalizedText CannotFollow(LocalizedText why) => SessionMsg.CannotFollowLinkText(TerminalEvidence.Name(name), why);
        // The link itself first, on its own lane: lstat and readlink never leave the mount that holds it. Each target is then
        // resolved, and its folder's refusal read, on the lane of the mount it names, hop by hop: a target on a mount that
        // stopped answering holds that mount's lane, never the lane of every check of the link's own folder (review round 5,
        // #3).
        RunLaneCheck(path, () => ReadLinkHop(path), (hop, problem) =>
        {
            if (Gone()) return;
            if (problem is not null) Say(CannotFollow(problem.Shown));
            else if (hop.Problem is { } words) Say(CannotFollow(TerminalText.Evidence(words)));
            else Resolve(hop.Next!, 1);
        });

        void Resolve(string target, int hops)
        {
            if (hops > MaxLinkHops) { Say(CannotFollow(SessionMsg.LinkPartLoopLinksText)); return; }
            RunLaneCheck(target, () => { hold?.Invoke(target); return ResolveHop(target, paths); }, (hop, problem) =>
            {
                if (Gone()) return;
                if (problem is not null) Say(CannotFollow(problem.Shown));
                else if (hop.Problem is { } words) Say(CannotFollow(TerminalText.Evidence(words)));
                else if (hop.Next is { } next) Resolve(next, hops + 1);
                else if (hop.Refusal is { } refusal) Say(refusal);
                else
                {
                    NavigateActive(Location.FileSystem(hop.Folder), hop.Directory ? null : Path.GetFileName(hop.Real));
                    Say(SessionMsg.FollowedLinkText(TerminalEvidence.Name(name), TerminalEvidence.Path(hop.Real)));
                }
            });
        }
    }

    /// <summary>Runs as each hop of a link follow past the link itself starts on its lane, for tests that hold it.</summary>
    internal Action<string>? HoldFollowForTests { get; set; }

    private static LocalizedText FollowingLink(string name) => SessionMsg.FollowingLinkText(TerminalEvidence.Name(name));

    /// <summary>How many links one follow passes through before it is taken as a loop (the systems' own limit is 40).</summary>
    private const int MaxLinkHops = 40;

    /// <summary>
    /// One hop of a link follow: the next path to resolve, or the real path at the end (whether a folder, the folder to open
    /// and that folder's refusal), or why it cannot be followed.
    /// </summary>
    private sealed record LinkHop(string? Next, string Real = "", bool Directory = false, string Folder = "", LocalizedText? Refusal = null,
        LocalizedText? Problem = null);

    /// <summary>The link itself: where it points, joined to the link's folder and normalized. Read without leaving its mount.</summary>
    private static LinkHop ReadLinkHop(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not { } target) return new(null, Problem: SessionMsg.ItemNoLongerLinkText);
            return new(Path.GetFullPath(Path.IsPathRooted(target) ? target : Path.Join(Path.GetDirectoryName(path), target)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(null, Problem: ErrorText.ForPeople(ex)); }
    }

    /// <summary>
    /// One hop of a target, looked at from the root down: the first link on the way gives the next hop (its target with the
    /// rest of the path). With none, the target is real, and whether it is a folder, the folder to open and that folder's
    /// refusal are read on its own mount.
    /// </summary>
    private static LinkHop ResolveHop(string target, ITerminalSessionPaths paths)
    {
        try
        {
            foreach (string part in TerminalLocalFacts.AncestorsFromRoot(target))
            {
                if (new FileInfo(part).LinkTarget is { } linked)
                {
                    string to = Path.IsPathRooted(linked) ? linked : Path.Join(Path.GetDirectoryName(part), linked);
                    string rest = Path.GetRelativePath(part, target);
                    return new(Path.GetFullPath(rest == "." ? to : Path.Join(to, rest)));
                }
                if (!Directory.Exists(part) && !File.Exists(part))
                    return new(null, Problem: SessionMsg.LinkPointsNowhereText(TerminalEvidence.OutsideText(target)));
            }
            bool directory = Directory.Exists(target);
            string folder = directory ? target : Path.GetDirectoryName(target) ?? target;
            return new(null, target, directory, folder, paths.RefusalShown(folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { return new(null, Problem: ErrorText.ForPeople(ex)); }
    }
}
