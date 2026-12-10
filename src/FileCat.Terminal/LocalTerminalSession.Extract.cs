using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Recovery;

namespace FileCat.Terminal;

/// <summary>
/// F5 inside an archive reviews an extraction of the marked members (or the focused one) into the TARGET panel's local
/// folder. The destination folder's identity is captured at review and checked again before anything is written and at
/// every publication. The shared stream executor stages each member, never lets a name escape the folder, skips link
/// members and asks (or skips) when a name exists.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class ExtractReview(IReadOnlyList<ItemRef> members, Location source, ListingModel origin, long markRevision,
        Location destination, string archiveName, Location? resultOrigin, bool recovery)
    {
        internal IReadOnlyList<ItemRef> Members { get; } = members;
        internal Location Source { get; } = source;
        internal ListingModel Origin { get; } = origin;
        internal long MarkRevision { get; } = markRevision;
        internal Location Destination { get; } = destination;
        internal string ArchiveName { get; } = archiveName;
        internal Location? ResultOrigin { get; } = resultOrigin;
        internal bool Recovery { get; } = recovery;
        internal bool Device => Source.Scheme == Schemes.Mtp;
        internal ConflictPolicy Conflicts = ConflictPolicy.Ask;
        internal DestinationPathReview? Reviewed;
        internal IReadOnlyDictionary<ItemRef, SourcePathReview>? ReviewedLocalSources;
        internal bool SourcesReady;
        /// <summary>Its sources and destination have been checked, well or not (C-01's readiness; review round 3, M1).</summary>
        internal bool Checked;
        internal bool MixedLocal => Members.Any(member => member.Parent.IsFileSystem);
        internal int InspectIndex, Offset, DetailOffset;
        /// <summary>Rows the list or details last had on screen: a page for PgUp/PgDn.</summary>
        internal int BodyRows = 1;
        /// <summary>Where Esc returns: the panels, or the evidence page the review was opened from.</summary>
        internal Page ReturnPage = Page.Panels;
        internal bool Details;
        internal string? Problem;
    }

    private ExtractReview? _extract;

    /// <summary>Runs as the review's checks start, for tests that hold them while a key arrives.</summary>
    internal Action? HoldExtractChecksForTests { get; set; }

    private void OpenExtractReview(IReadOnlyList<ItemRef>? selected = null, Location? resultOrigin = null, bool targetChecked = false)
    {
        if (ExitPending()) return;
        if (Active.Location is not { } source ||
            selected is null && !InArchive(Active) && source.Scheme is not (Schemes.Recovery or Schemes.Mtp)) return;
        bool recovery = source.Scheme == Schemes.Recovery;
        bool device = source.Scheme == Schemes.Mtp;
        string refused = recovery ? "Recover into a local folder: open one in the TARGET panel."
            : device ? "Copy device items into a local folder: open one in the TARGET panel."
            : "Extract into a local folder: open one in the TARGET panel.";
        if (Target.Location is not { IsFileSystem: true } destination) { _status = refused; return; }
        // TARGET's refusal stats its path: read off the loop, and the review opens when it passes (review round 3, pages #3).
        if (!targetChecked)
        {
            WhenPathAllowed(destination.Path, VisiblePage == Page.Panels ? PanelAsNow() : PageAsNow(),
                () => OpenExtractReview(selected, resultOrigin, targetChecked: true), refused);
            return;
        }
        var members = selected?.ToArray() ?? Active.GetSelection(includeHiddenMarks: false)
            .Where(item => item.Kind is EntryKind.File or EntryKind.Directory).ToArray();
        if (members.Length == 0) { _status = recovery ? "Mark or focus deleted items to recover." : device
            ? "Mark or focus device files or folders to copy." : "Mark or focus the members to extract."; return; }
        if (device && members.Any(member => member.Kind is not (EntryKind.File or EntryKind.Directory) ||
            member.Kind == EntryKind.File && member.Size < 0 ||
            string.IsNullOrEmpty(member.ProviderSourceIdentity) || member.Flags.HasFlag(EntryFlags.Unavailable)))
        {
            _status = FitKeys(_width,
                "MTP copy needs available files or folders with object IDs; file sizes must be known. Clear other marks.",
                "MTP copy needs available items with object IDs and known sizes.",
                "MTP copy needs items with IDs and known sizes.");
            return;
        }
        if (recovery && members.Any(member => member.Flags.HasFlag(EntryFlags.Unavailable)))
        {
            _status = Active.MarkedCount == 0 && members.Length == 1 ? members[0].RecoveryDetails switch
            {
                RecoveryVolumeTag => FitKeys(_width, "FileCat could not read this volume's file system; nothing in it can be recovered.",
                    "This volume's file system is unknown; nothing to recover."),
                RecoveryEntryTag { State: RecoveryState.NameOnly } => FitKeys(_width,
                    "Only this item's name survives; there is no content to recover.", "Only the name survives; nothing to recover."),
                // Past a FAT file's first cluster the run is a guess: only its start is known to be overwritten.
                RecoveryEntryTag { State: RecoveryState.Overwritten, RunGuessed: true } => FitKeys(_width,
                    "Its first cluster holds other data now, and FileCat cannot locate the rest; nothing to recover.",
                    "Its start holds other data now; the rest cannot be located. Nothing to recover.",
                    "Its start is overwritten; nothing to recover."),
                RecoveryEntryTag { State: RecoveryState.Overwritten } => FitKeys(_width,
                    "Other data uses this item's space now; there is no content to recover.", "Overwritten; nothing to recover."),
                _ => "This item has no content to recover.",
            }
            : FitKeys(_width, "A selected item is name-only or overwritten. Clear that mark and review recoverable items.",
                "A selected item is name-only or overwritten; clear that mark first.",
                "A selected item has no content; clear that mark.");
            return;
        }
        int archiveCount = resultOrigin is null ? 0 : members.Where(item => !item.Parent.IsFileSystem)
            .Select(item => item.Parent.Container).Distinct().Count();
        var review = _extract = new ExtractReview(members, source, Active, Active.MarkRevision, destination,
            device ? Active.Provider!.GetDisplayPath(source) : resultOrigin is null ? Path.GetFileName(OuterPath(source) ?? "") : members.Any(item => item.Parent.IsFileSystem)
                ? "local files + " + Many(archiveCount, "archive") : Many(archiveCount, "archive"), resultOrigin, recovery);
        _page = Page.ExtractReview;
        var files = _jobs.FileOperations;
        var hold = HoldExtractChecksForTests;
        _ = Task.Run(() =>
        {
            hold?.Invoke();
            DestinationPathReview? reviewed = null;
            Dictionary<ItemRef, SourcePathReview>? reviewedLocal = null;
            string? error = null;
            bool sourcesReady = false;
            try
            {
                reviewed = DestinationPathReview.Capture(destination.Path, files, () => { });
                if (review.MixedLocal)
                {
                    reviewedLocal = new Dictionary<ItemRef, SourcePathReview>();
                    foreach (var member in members.Where(item => item.Parent.IsFileSystem))
                    {
                        if (member.Kind != EntryKind.File || member.FileSystemPath is not { } path ||
                            !SourcePathReview.MatchesSelectionMetadata(member, files) ||
                            SourcePathReview.Capture(path, files) is not { } local ||
                            local.Info.IsDirectory || local.Info.IsLink ||
                            local.Identity is null || local.MountId is null)
                            throw new IOException("A collected local file changed since its reference was saved. Refresh the original and review again.");
                        reviewedLocal.Add(member, local);
                    }
                }
                sourcesReady = members.GroupBy(item => item.Parent.Scheme).All(group =>
                    group.Key == Schemes.FileSystem
                        ? OperatingSystem.IsLinux() && reviewedLocal is not null &&
                          group.All(item => reviewedLocal.TryGetValue(item, out var local) &&
                              item.FileSystemPath is { } path && local.Matches(path, files, () => { }))
                        : _providers.Get(group.Key) is ISelectedSourceReview checker &&
                          checker.MatchesSelectedSources(group.ToArray(), CancellationToken.None));
                if (!sourcesReady) error = recovery
                    ? "The selected image or deleted-item evidence changed or lacks a stable identity. Rescan and review again."
                    : device ? "A selected device object changed or could not be checked. Refresh the device and review again."
                    : review.MixedLocal ? "A selected local or archive original changed or could not be checked. Refresh it and review again."
                    : "A selected archive member changed or could not be checked. Refresh its original and review again.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or NotSupportedException or InvalidOperationException)
            { error = "Source or destination check failed: " + ex.Message; }
            _owner.TryPost(() =>
            {
                if (_disposed || _extract != review) return;
                review.Reviewed = reviewed;
                review.ReviewedLocalSources = reviewedLocal;
                review.SourcesReady = sourcesReady;
                review.Problem = error;
                review.Checked = true;
                Changed?.Invoke();
            });
        });
    }

    private void ExtractReviewKey(KeyChord key)
    {
        if (_extract is not { } review) { _page = Page.Panels; return; }
        // Esc goes back one level (M-56): from the details to the list, then out of the review.
        if (key == new KeyChord("Escape", KeyMods.None) && review.Details) { review.Details = false; review.DetailOffset = 0; return; }
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            _extract = null;
            _page = review.ReturnPage == Page.RecoveryEvidence && _recoveryEvidence is not null ? Page.RecoveryEvidence : Page.Panels;
            _status = (review.Recovery ? "Recovery" : review.Device || review.MixedLocal ? "Copy" : "Extraction") +
                " review closed; nothing was written.";
            return;
        }
        if (key.Mods != KeyMods.None) return;
        int page = Math.Max(1, review.BodyRows);
        switch (key.Key)
        {
            case "F3": review.Details = !review.Details; review.DetailOffset = 0; return;
            case "Up":
                if (review.Details) review.DetailOffset = Math.Max(0, review.DetailOffset - 1);
                else review.InspectIndex = Math.Max(0, review.InspectIndex - 1);
                return;
            case "Down":
                if (review.Details) review.DetailOffset++;
                else review.InspectIndex = Math.Min(review.Members.Count - 1, review.InspectIndex + 1);
                return;
            case "Left" when review.Details:
                review.InspectIndex = Math.Max(0, review.InspectIndex - 1); review.DetailOffset = 0; return;
            case "Right" when review.Details:
                review.InspectIndex = Math.Min(review.Members.Count - 1, review.InspectIndex + 1); review.DetailOffset = 0; return;
            case "PageUp":
                if (review.Details) review.DetailOffset = Math.Max(0, review.DetailOffset - page);
                else review.InspectIndex = Math.Max(0, review.InspectIndex - page);
                return;
            case "PageDown":
                if (review.Details) review.DetailOffset += page;
                else review.InspectIndex = Math.Min(review.Members.Count - 1, review.InspectIndex + page);
                return;
            // Home and End as on the evidence pages: the first or last root, or the top or end of its details.
            case "Home":
                if (review.Details) review.DetailOffset = 0;
                else review.InspectIndex = 0;
                return;
            case "End":
                if (review.Details) review.DetailOffset = int.MaxValue;
                else review.InspectIndex = Math.Max(0, review.Members.Count - 1);
                return;
        }
        if (key == new KeyChord("F2", KeyMods.None))
        {
            review.Conflicts = review.Conflicts == ConflictPolicy.Ask ? ConflictPolicy.Skip : ConflictPolicy.Ask;
            return;
        }
        if (key != new KeyChord("Enter", KeyMods.None)) return;
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        // While the checks run the page says so; an Enter meanwhile is noted by C-01's guard, and the page asks first once
        // it is ready (review round 3, M1). It no longer puts its own words in Problem, which says how the checks ended.
        if (!review.Checked) return;
        if (review.Reviewed is not { } reviewed || !review.SourcesReady || review.Problem is not null)
        { review.Problem ??= "The source and destination could not be checked; review again."; return; }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost) return;
            if (Target.Location != review.Destination || Active.Location != review.Source ||
                Active.MarkRevision != review.MarkRevision || Active.State != FileCat.Core.Listing.ListingState.Complete ||
                Active.IsRefreshing)
            { review.Problem = "A panel moved since this review; press Esc and review again."; return; }
            if (review.ResultOrigin is { } resultOrigin &&
                (_providers.For(resultOrigin) is not ResultSetProvider resultProvider ||
                 resultProvider.Get(resultOrigin) is not { } set || !review.Members.All(set.Contains)))
            { review.Problem = "A collected reference changed. Review the working set again."; return; }
            try
            {
                var job = _jobs.SubmitWithRegistration(new JobRequest
                {
                    Kind = JobKind.Extract,
                    Sources = review.Members,
                    Destination = review.Destination,
                    Options = new TransferOptions { Conflicts = review.Conflicts, Flatten = review.ResultOrigin is not null },
                    ExpectedSources = review.ReviewedLocalSources,
                    ExpectedDestinationPath = reviewed,
                    RequireSourceListingRevision = true,
                    Description = review.Recovery
                        ? $"Recover {Many(review.Members.Count, "item")} from {review.ArchiveName}"
                        : review.Device ? $"Copy {Many(review.Members.Count, "device item")} from {review.ArchiveName}"
                        : review.MixedLocal ? $"Copy {Many(review.Members.Count, "local + archive original")}"
                        : $"Extract {Many(review.Members.Count, "member")} of {review.ArchiveName}",
                }, job => _origins.TryAdd(job, (review.Origin, review.Source, review.MarkRevision)));
                _status = review.Recovery
                    ? $"{job.ShortId} recovers {Many(review.Members.Count, "item")} - F12 shows it."
                    : $"{job.ShortId} {(review.MixedLocal || review.Device ? "copies" : "extracts")} {Many(review.Members.Count, "item")} - F12 shows it.";
                _extract = null;
                _recoveryEvidence = null;
                _page = Page.Panels;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            { review.Problem = ex.Message; }
        }
    }

    private void DrawExtractReview(TerminalFrame frame)
    {
        if (_extract is not { } review) return;
        // Counts in the terminal's invariant style (the current culture showed 1?006 on a LANG=C Mac), with real plurals.
        int count = review.Members.Count;
        frame.Put(0, 0, review.Recovery
                ? $"=^.^=  RECOVER / IMAGE  {Many(count, "item")} from {TerminalText.Evidence(review.ArchiveName)}"
                : review.Device
                    ? $"=^.^=  COPY / DEVICE  {Many(count, "item")} from {ShownDevicePath(review.Source, review.Origin.Provider)}"
                : review.MixedLocal
                    ? $"=^.^=  COPY / WORKING SET  {Many(count, "file")} from {TerminalText.Evidence(review.ArchiveName)}"
                    : $"=^.^=  EXTRACT  {Many(count, "member")} of {TerminalText.Evidence(review.ArchiveName)}", true,
            tone: FrameTone.Accent);
        // A device folder shows as the panel's location row shows it, each separator single (H-17).
        frame.Put(2, 0, "From  " + (review.Recovery && review.Origin.Location is { Scheme: Schemes.Recovery } origin
            ? RecoveryFrom(origin, _width - 6)
            : review.Device ? TerminalText.ReviewCell("\"" + ShownDevicePath(review.Source, review.Origin.Provider) + "\"", Math.Max(4, _width - 6))
            : QuotedTail(DisplayPath(review.Origin), _width - 6)));
        frame.Put(3, 0, "To    " + QuotedTail(review.Destination.Path, _width - 6), tone: FrameTone.Target);
        int files = review.Members.Count(member => member.Kind == EntryKind.File);
        int folders = review.Members.Count - files;
        long bytes = review.Members.Where(member => member.Kind == EntryKind.File && member.Size > 0).Sum(member => member.Size);
        // What the roots are, without zero counts and without "marked": a focused item is a root too.
        string roots = string.Join(", ", new[]
        {
            files == 0 ? null : $"{Many(files, "file")} ({TerminalText.Bytes(bytes)})",
            folders == 0 ? null : Many(folders, "folder"),
        }.Where(part => part is not null));
        frame.Put(4, 0, FitKeys(_width,
            "Roots: " + roots + (folders > 0 ? " with their contents" : ""),
            "Roots: " + roots + (folders > 0 ? " with contents" : ""), roots));
        // A recovery root's own summary heads its details, so the review-wide caution leaves its row to them (60x18).
        string? caution = review.Recovery && review.Details ? null : review.Device && folders > 0
            ? FitKeys(_width, "Folder contents are read during copy; they may change before publication.",
                "Folder contents are read during copy and may change.")
            : review.Recovery ? RecoveryRootCaution(review.Members) : null;
        if (caution is not null) frame.Put(5, 0, caution, limit: _width, tone: FrameTone.Warning);
        // The verdict comes first: one that does not fit wraps (up to three lines), and the list or details below take the
        // rows left, one blank row above the policy line. Only a problem's text is escaped; FileCat's own words stay as they are.
        string verdict = review.Problem is { } problem ? TerminalText.Evidence(problem)
            : review.Reviewed is null || !review.SourcesReady ? "Checking selected sources and the destination folder…"
            : review.Recovery ? review.Details ? "Ready. Each file appears in TARGET only once it is fully written."
                : "Ready. Each file appears in TARGET only once it is fully written; F3 Details shows each root's source and state."
            : review.Device ? "Ready. Device identity and size are rechecked; content is not a frozen snapshot."
            : review.MixedLocal ? "Ready. Files use held Linux staging; each source and destination is checked again."
            : "Ready. Members are staged; links are skipped.";
        var verdictLines = TerminalText.WordWrap(verdict, Math.Max(1, _width - 1)).ToList();
        int shown = Math.Clamp(verdictLines.Count, 1, Math.Max(1, Math.Min(3, _height - 11)));
        if (verdictLines.Count > shown)
            verdictLines[shown - 1] = string.Concat(verdictLines.Skip(shown - 1));
        int policyRow = _height - 3 - shown;
        int bodyRow = caution is null ? 5 : 6;
        int rows = review.BodyRows = Math.Max(1, policyRow - 1 - bodyRow);
        review.InspectIndex = Math.Clamp(review.InspectIndex, 0, review.Members.Count - 1);
        string position;
        if (review.Details)
        {
            var member = review.Members[review.InspectIndex];
            var sourcePath = _providers.For(member.Parent).GetDisplayPath(member.Parent).TrimEnd('/') + "/" + member.Name;
            var targetPath = Path.Join(review.Destination.Path, member.Name);
            string kind = member.IsContainer ? "folder" : "file";
            // A recovery root names its volume in the heading and its path inside the volume below: the image is on the
            // From line (one quoted path mixing the image, FileCat's "deleted items" and the item misled, the fourth review).
            string volumeText = review.Recovery && member.Parent.Session is { } volumeNumber
                ? $" in volume {volumeNumber}" + (_recovery.FileSystemOf(member.Parent) is { } system ? $" ({system})" : "") : "";
            if (review.Recovery) sourcePath = RecoveryItemPath(member.Parent, member.Name);
            string summary = review.Recovery ? RecoveryRootSummary(member.RecoveryDetails) : "";
            var details = new List<(string Text, FrameTone Tone)>
            {
                ((review.Recovery ? $"SOURCE · {kind}{volumeText} of the read-only image" :
                    review.Device ? $"SOURCE · device {kind}: its object, size and time" :
                    member.Parent.IsFileSystem ? "SOURCE · exact reviewed local file" :
                    $"SOURCE · exact archive {(member.IsContainer ? "folder" : "member")}") +
                    (member.Ordinal > 0 ? $" · occurrence {UiCount(member.Ordinal + 1)}" : ""), FrameTone.Muted),
            };
            // Paths and evidence wrap at words and after separators, so an escape such as \u{203A} stays whole.
            int wrap = Math.Max(1, _width - 2);
            // The root's state first: what it is and what of it will be zero-filled, in its own tone.
            if (summary.Length > 0)
                details.InsertRange(0, TerminalText.WordWrap(summary, wrap).Select(line => (line,
                    member.RecoveryDetails is RecoveryEntryTag { State: RecoveryState.Recoverable, Uncertain: false } ? FrameTone.Success
                    : member.RecoveryDetails is RecoveryEntryTag { DeletedFolder: true } or RecoveryEntryTag { State: null }
                        or RecoveryVolumeTag ? FrameTone.Default : FrameTone.Warning)));
            details.AddRange(TerminalText.WordWrap(TerminalText.PathEvidence(sourcePath), wrap)
                .Select(line => (line, FrameTone.Default)));
            if (review.Device)
            {
                details.AddRange(TerminalText.WordWrap("Object ID  " + TerminalText.Evidence(member.ProviderSourceIdentity ?? "unavailable"), wrap)
                    .Select(line => (line, FrameTone.Muted)));
                details.Add((member.Kind == EntryKind.Directory ? "Listed bytes  folder contents are checked as copied" :
                    $"Listed bytes  {UiCount(member.Size)}", FrameTone.Muted));
                details.Add(("Listed UTC  " + (member.Modified > 0 && member.Modified <= DateTime.MaxValue.Ticks
                    ? new DateTime(member.Modified, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture) : "unavailable"),
                    FrameTone.Muted));
            }
            // DESTINATION comes before the evidence: a partly lost root's long notes pushed it off a 60x18 screen.
            details.Add(("DESTINATION · proposed name in TARGET", FrameTone.Muted));
            details.AddRange(TerminalText.WordWrap(TerminalText.PathEvidence(targetPath), wrap)
                .Select(line => (line, FrameTone.Target)));
            // A whole file's state in the success tone; one whose bytes are not all its own, or none, as a warning.
            if (review.Recovery && RecoveryMemberEvidence(member) is { Length: > 0 } evidence)
                // The summary above carries a whole file's success tone; its notes are plain text, as on its evidence page.
                details.AddRange(TerminalText.WordWrap(evidence, wrap).Select(line => (line,
                    member.RecoveryDetails is RecoveryEntryTag { State: RecoveryState.Recoverable, Uncertain: false } ? FrameTone.Default
                    // A folder's or volume's notes are not a warning of their own: its files carry their own states.
                    : member.RecoveryDetails is RecoveryEntryTag { DeletedFolder: true } or RecoveryEntryTag { State: null }
                        or RecoveryVolumeTag ? FrameTone.Default : FrameTone.Warning)));
            // Every zero-filled range when there are several (the summary names the first), in the file's own offsets.
            if (review.Recovery && member.RecoveryDetails is RecoveryEntryTag { ZeroFilled.Count: > 1 } lossy)
            {
                foreach (var (offset, length) in lossy.ZeroFilled.Take(4))
                    details.Add(($"Zero-filled at file offsets 0x{offset:X}-0x{offset + length - 1:X} ({TerminalText.Bytes(length)})", FrameTone.Warning));
                if (lossy.ZeroFilled.Count > 4)
                    details.Add(("and " + Many(lossy.ZeroFilled.Count - 4, "more range"), FrameTone.Warning));
            }
            review.DetailOffset = Math.Clamp(review.DetailOffset, 0, Math.Max(0, details.Count - rows));
            for (int i = 0; i < rows && i + review.DetailOffset < details.Count; i++)
            {
                var (line, tone) = details[i + review.DetailOffset];
                frame.Put(bodyRow + i, 2, line, limit: _width - 2, tone: tone);
            }
            // Named keys: in LANG=C the arrows fall back to ^v and <>, which read as other keys.
            string where = $"Root {UiCount(review.InspectIndex + 1)}/{UiCount(count)}   Lines {UiCount(review.DetailOffset + 1)}-" +
                $"{UiCount(Math.Min(details.Count, review.DetailOffset + rows))}/{UiCount(details.Count)}";
            position = FitKeys(_width, where + "   Up/Down PgUp/PgDn Scroll  Home/End Jump   Left/Right Root",
                where + "  Up/Down PgUp/PgDn Home/End  Left/Right Root",
                where + "  Up/Down PgUp/PgDn  Left/Right Root", where + "  Up/Down Left/Right", where);
        }
        else
        {
            review.Offset = Math.Clamp(review.Offset, 0, Math.Max(0, review.Members.Count - rows));
            if (review.InspectIndex < review.Offset) review.Offset = review.InspectIndex;
            if (review.InspectIndex >= review.Offset + rows) review.Offset = review.InspectIndex - rows + 1;
            for (int i = 0; i < rows && i + review.Offset < review.Members.Count; i++)
            {
                int index = i + review.Offset;
                var member = review.Members[index];
                string path = review.ResultOrigin is null ? member.Name :
                    _providers.For(member.Parent).GetDisplayPath(member.Parent).TrimEnd('/') + "/" + member.Name;
                string prefix = (index == review.InspectIndex ? "> " : "  ") + UiCount(index + 1) + ". ";
                // A recovery root shows its size and, when its bytes are not all its own, its state.
                string state = review.Recovery ? RecoveryRootState(member.RecoveryDetails) : "";
                string suffix = (review.Recovery && member.Kind == EntryKind.File && member.Size >= 0
                    ? "  " + TerminalText.Bytes(member.Size) : "") + state;
                frame.Put(bodyRow + i, 0, prefix + TerminalText.TailCell(TerminalText.PathEvidence(path) +
                    (member.Kind == EntryKind.Directory ? "/" : ""),
                    Math.Max(4, _width - TerminalText.Width(prefix) - TerminalText.Width(suffix))) + suffix,
                    limit: _width, tone: index == review.InspectIndex ? FrameTone.Mark
                        : RecoveryStateWarns(member.RecoveryDetails) || state.Contains(" inside", StringComparison.Ordinal)
                            ? FrameTone.Warning : FrameTone.Default);
            }
            string range = $"Roots {UiCount(Math.Min(count, review.Offset + 1))}-" +
                $"{UiCount(Math.Min(count, review.Offset + rows))}/{UiCount(count)}";
            position = FitKeys(_width, range + "   Up/Down Select   PgUp/PgDn Page   Home/End First/Last",
                range + "   Up/Down Select   PgUp/PgDn Page   Home/End", range + "   Up/Down Select   PgUp/PgDn Page",
                range + "  Up/Down PgUp/PgDn", range);
        }
        string policy = folders > 0
            ? review.Conflicts == ConflictPolicy.Ask
                ? FitKeys(_width, "Existing files ASK in Operations; folders MERGE into matching folders.",
                    "Files ASK in Operations; folders MERGE.")
                : FitKeys(_width, "Existing files SKIP; folders MERGE into matching folders.", "Files SKIP; folders MERGE.")
            : review.Conflicts == ConflictPolicy.Ask
                ? FitKeys(_width, "Existing names: ASK. The job waits in Operations for each decision.",
                    "Existing names: ASK, each decided in Operations.")
                : FitKeys(_width, "Existing names: SKIP. Existing items stay as they are.", "Existing names: SKIP; they stay.");
        frame.Put(policyRow, 0, policy, tone: FrameTone.Mark);
        frame.Put(policyRow + 1, 0, position, limit: _width, tone: FrameTone.Muted);
        for (int i = 0; i < shown; i++)
            frame.Put(policyRow + 2 + i, 0, verdictLines[i], limit: _width,
                tone: review.Problem is not null ? FrameTone.Warning : FrameTone.Success);
        // One name per key: F3 opens Details and returns to the List; F2 says what it changes.
        string verb = review.Recovery ? "Recover" : review.Device || review.MixedLocal ? "Copy" : "Extract";
        // In the details, Esc returns to the list as F3 does (M-56).
        string f3 = review.Details ? "F3/Esc List" : "F3 Details  Esc Cancel";
        frame.Put(_height - 1, 0, FitKeys(_width, $"Enter {verb}  F2 Ask/Skip existing  {f3}",
            $"Enter {verb}  F2 Ask/Skip  {f3}"), tone: FrameTone.Accent);
    }

    /// <summary>
    /// Partly lost and uncertain files the recovery would copy, said before Enter: the roots themselves and the files
    /// inside folder and volume roots (a folder's contents were invisible before, the second review's H1).
    /// </summary>
    private string? RecoveryRootCaution(IReadOnlyList<ItemRef> members)
    {
        int partial = 0, uncertain = 0, incomplete = 0;
        foreach (var member in members)
        {
            switch (member.RecoveryDetails)
            {
                case RecoveryVolumeTag volume:
                    partial += volume.Inside.Partial;
                    uncertain += volume.Inside.Uncertain;
                    incomplete += volume.Inside.Incomplete;
                    break;
                case RecoveryEntryTag tag when member.IsContainer:
                    partial += tag.Inside.Partial;
                    uncertain += tag.Inside.Uncertain;
                    incomplete += tag.Inside.Incomplete;
                    break;
                case RecoveryEntryTag tag when RecoveryIncomplete(tag):
                    incomplete++;
                    break;
                case RecoveryEntryTag tag when tag.State == RecoveryState.Partial:
                    partial++;
                    break;
                case RecoveryEntryTag tag when tag.State == RecoveryState.Uncertain || tag.State == RecoveryState.Recoverable && tag.Uncertain:
                    uncertain++;
                    break;
            }
        }
        if (partial == 0 && uncertain == 0 && incomplete == 0) return null;
        string wide = string.Join("; ", new[]
        {
            partial == 0 ? null : $"{Many(partial, "file")} partly lost: missing ranges are zero-filled",
            incomplete == 0 ? null : $"{Many(incomplete, "file")} incomplete: bytes not found are zero-filled",
            uncertain == 0 ? null : $"{Many(uncertain, "file")} uncertain: check the recovered bytes",
        }.Where(part => part is not null)) + ".";
        string narrow = string.Join(", ", new[]
        {
            partial == 0 ? null : $"{UiCount(partial)} partly lost (zero-filled gaps)",
            incomplete == 0 ? null : $"{UiCount(incomplete)} incomplete (zero-filled gaps)",
            uncertain == 0 ? null : $"{UiCount(uncertain)} uncertain",
        }.Where(part => part is not null)) + ".";
        return FitKeys(_width, wide, narrow);
    }

    /// <summary>A quoted path that keeps its end when too wide (H-12): its middle is cut with '…', never its last name.</summary>
    private static string QuotedTail(string path, int cells) => TerminalText.ReviewPath(path, Math.Max(4, cells));
}
