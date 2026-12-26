using System.Globalization;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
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
        Location destination, string? archiveName, LocalizedText sourceName, Location? resultOrigin, bool recovery)
    {
        internal IReadOnlyList<ItemRef> Members { get; } = members;
        internal Location Source { get; } = source;
        internal ListingModel Origin { get; } = origin;
        internal long MarkRevision { get; } = markRevision;
        internal Location Destination { get; } = destination;

        /// <summary>The file name of the archive or the image; null for a device and for the originals of a working set.</summary>
        internal string? ArchiveName { get; } = archiveName;

        /// <summary>Where the members come from, for the job's title.</summary>
        internal LocalizedText SourceName { get; } = sourceName;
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
        internal CopyOut What => Recovery ? CopyOut.Recover : Device ? CopyOut.Device : MixedLocal ? CopyOut.WorkingSet : CopyOut.Extract;
        internal int InspectIndex, Offset, DetailOffset;
        /// <summary>Rows the list or details last had on screen: a page for PgUp/PgDn.</summary>
        internal int BodyRows = 1;
        /// <summary>Where Esc returns: the panels, or the evidence page the review was opened from.</summary>
        internal Page ReturnPage = Page.Panels;
        internal bool Details;
        internal LocalizedText? Problem;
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
        var refused = recovery ? ArchivesMsg.RecoverIntoLocalFolderOpenOneText
            : device ? ArchivesMsg.CopyDeviceItemsIntoLocalFolderText
            : ArchivesMsg.ExtractIntoLocalFolderOpenOneText;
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
        if (members.Length == 0) { _status = recovery ? ArchivesMsg.MarkFocusDeletedItemsToRecoverText : device
            ? ArchivesMsg.MarkFocusDeviceFilesFoldersToText : ArchivesMsg.MarkFocusMembersToExtractText; return; }
        if (device && members.Any(member => member.Kind is not (EntryKind.File or EntryKind.Directory) ||
            member.Kind == EntryKind.File && member.Size < 0 ||
            string.IsNullOrEmpty(member.ProviderSourceIdentity) || member.Flags.HasFlag(EntryFlags.Unavailable)))
        {
            _status = FitKeys(_width, ArchivesMsg.MtpCopyNeedsKnownItems());
            return;
        }
        if (recovery && members.Any(member => member.Flags.HasFlag(EntryFlags.Unavailable)))
        {
            _status = Active.MarkedCount == 0 && members.Length == 1 ? members[0].RecoveryDetails switch
            {
                RecoveryVolumeTag => FitKeys(_width, ArchivesMsg.FileCatCouldNotReadThisVolumes()),
                RecoveryEntryTag { State: RecoveryState.NameOnly } => FitKeys(_width,
                    ArchivesMsg.OnlyThisItemsNameSurvivesThere()),
                // Past a FAT file's first cluster the run is a guess: only its start is known to be overwritten.
                RecoveryEntryTag { State: RecoveryState.Overwritten, RunGuessed: true } => FitKeys(_width,
                    ArchivesMsg.ItsFirstClusterHoldsOtherData()),
                RecoveryEntryTag { State: RecoveryState.Overwritten } => FitKeys(_width,
                    ArchivesMsg.OtherDataUsesThisItemsSpace()),
                _ => ArchivesMsg.ThisItemHasNoContentToText,
            }
            : FitKeys(_width, ArchivesMsg.SelectedItemNameOnlyOverwrittenClear());
            return;
        }
        int archiveCount = resultOrigin is null ? 0 : members.Where(item => !item.Parent.IsFileSystem)
            .Select(item => item.Parent.Container).Distinct().Count();
        string? archiveName = device || resultOrigin is not null ? null : Path.GetFileName(OuterPath(source) ?? "");
        var sourceName = device ? LocalizedText.Of(MessageArg.Path(PathValue.Shown(Active.Provider!.GetDisplayPath(source))))
            : archiveName is not null ? LocalizedText.Of(MessageArg.Name(archiveName))
            : members.Any(item => item.Parent.IsFileSystem) ? ArchivesMsg.LocalFilesAndArchivesText(ArchivesMsg.ArchivesCountedText(archiveCount))
            : ArchivesMsg.ArchivesCountedText(archiveCount);
        var review = _extract = new ExtractReview(members, source, Active, Active.MarkRevision, destination,
            archiveName, sourceName, resultOrigin, recovery);
        _page = Page.ExtractReview;
        var files = _jobs.FileOperations;
        var hold = HoldExtractChecksForTests;
        _ = Task.Run(() =>
        {
            hold?.Invoke();
            DestinationPathReview? reviewed = null;
            Dictionary<ItemRef, SourcePathReview>? reviewedLocal = null;
            LocalizedText? error = null;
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
                            throw Fault.New<IOException>(ArchivesMsg.CollectedLocalFileChangedSinceItsText);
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
                    ? ArchivesMsg.SelectedImageDeletedItemEvidenceChangedText
                    : device ? ArchivesMsg.SelectedDeviceObjectChangedCouldNotText
                    : review.MixedLocal ? ArchivesMsg.SelectedLocalArchiveOriginalChangedCouldText
                    : ArchivesMsg.SelectedArchiveMemberChangedCouldNotText;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or NotSupportedException or InvalidOperationException)
            { error = ArchivesMsg.SourceDestinationCheckFailedDetailText(ErrorText.ForPeople(ex)); }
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
            _status = review.Recovery
                ? ArchivesMsg.RecoveryReviewClosedNothingWrittenText
                : review.Device || review.MixedLocal
                ? ArchivesMsg.CopyReviewClosedNothingWrittenText
                : ArchivesMsg.ExtractionReviewClosedNothingWrittenText;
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
        { review.Problem ??= ArchivesMsg.SourceDestinationCouldNotCheckedReviewText; return; }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost) return;
            if (Target.Location != review.Destination || Active.Location != review.Source ||
                Active.MarkRevision != review.MarkRevision || Active.State != FileCat.Core.Listing.ListingState.Complete ||
                Active.IsRefreshing)
            { review.Problem = ArchivesMsg.PanelMovedSinceThisReviewPressText(); return; }
            if (review.ResultOrigin is { } resultOrigin &&
                (_providers.For(resultOrigin) is not ResultSetProvider resultProvider ||
                 resultProvider.Get(resultOrigin) is not { } set || !review.Members.All(set.Contains)))
            { review.Problem = ArchivesMsg.CollectedReferenceChangedReviewWorkingSetText; return; }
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
                    Description = ArchivesMsg.CopyOutJobText(review.What, review.Members.Count, review.SourceName),
                }, job => _origins.TryAdd(job, (review.Origin, review.Source, review.MarkRevision)));
                _status = ArchivesMsg.CopyOutStartedText(review.What, job.ShortId, review.Members.Count);
                _extract = null;
                _recoveryEvidence = null;
                _page = Page.Panels;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            { review.Problem = ErrorText.ForPeople(ex); }
        }
    }

    private void DrawExtractReview(TerminalFrame frame)
    {
        if (_extract is not { } review) return;
        // Counts in the terminal's invariant style (the current culture showed 1?006 on a LANG=C Mac), with real plurals.
        int count = review.Members.Count;
        var origins = review.Device ? TerminalEvidence.Escaped(ShownDevicePath(review.Source, review.Origin.Provider))
            : review.ArchiveName is { } archive ? TerminalEvidence.OutsideText(archive) : review.SourceName;
        frame.PutTitle(Fmt.Gap(ArchivesMsg.CopyOutTitleText(review.What), ArchivesMsg.CopyOutItemsText(review.What, count, origins)));
        LocalizedText from = DisplayMsg.FromLabelText, to = DisplayMsg.ToLabelText;
        int column = ValueColumn(from, to);
        // A device folder shows as the panel's location row shows it, each separator single (H-17).
        PutFact(frame, 2, from, column, review.Recovery && review.Origin.Location is { Scheme: Schemes.Recovery } origin
            ? RecoveryFrom(origin, _width - column) : TerminalEvidence.Escaped(review.Device ? TerminalText.ReviewCell("\"" + ShownDevicePath(review.Source, review.Origin.Provider) + "\"", Math.Max(4, _width - column))
            : QuotedTail(DisplayPath(review.Origin), _width - column)));
        PutFact(frame, 3, to, column, TerminalEvidence.Escaped(QuotedTail(review.Destination.Path, _width - column)), FrameTone.Target);
        int files = review.Members.Count(member => member.Kind == EntryKind.File);
        int folders = review.Members.Count - files;
        long bytes = review.Members.Where(member => member.Kind == EntryKind.File && member.Size > 0).Sum(member => member.Size);
        // What the roots are, without zero counts and without "marked": a focused item is a root too.
        var roots = PlainList(files == 0 ? null : ArchivesMsg.RootFilesText(files, bytes),
            folders == 0 ? null : OperationsMsg.FoldersInFoldersText(folders));
        frame.Put(4, 0, FitKeys(_width, ArchivesMsg.RootsListed(folders > 0 ? RootsAre.WithFolders : RootsAre.Files, roots)));
        // A recovery root's own summary heads its details, so the review-wide caution leaves its row to them (60x18).
        var caution = review.Recovery && review.Details ? null : review.Device && folders > 0
            ? FitKeys(_width, ArchivesMsg.FolderContentsReadDuringCopyThey())
            : review.Recovery ? RecoveryRootCaution(review.Members) : null;
        if (caution is not null) frame.Put(5, 0, caution, limit: _width, tone: FrameTone.Warning);
        // The verdict comes first: one that does not fit wraps (up to three lines), and the list or details below take the
        // rows left, one blank row above the policy line.
        LocalizedText verdict = review.Problem is { } problem ? problem
            : review.Reviewed is null || !review.SourcesReady ? ArchivesMsg.CheckingSelectedSourcesDestinationFolderText
            : review.Recovery ? review.Details ? ArchivesMsg.ReadyEachFileAppearsTargetOnlyText
                : ArchivesMsg.ReadyEachFileAppearsTargetOnlyOnceText()
            : review.Device ? ArchivesMsg.ReadyDeviceIdentitySizeRecheckedContentText
            : review.MixedLocal ? ArchivesMsg.ReadyFilesUseHeldLinuxStagingText
            : ArchivesMsg.ReadyMembersStagedLinksSkippedText;
        var verdictLines = TerminalText.WordWrap(verdict.ToSegments(), Math.Max(1, _width - 1), Math.Max(1, Math.Min(3, _height - 11))).ToList();
        int shown = verdictLines.Count;
        int policyRow = _height - 3 - shown;
        int bodyRow = caution is null ? 5 : 6;
        int rows = review.BodyRows = Math.Max(1, policyRow - 1 - bodyRow);
        review.InspectIndex = Math.Clamp(review.InspectIndex, 0, review.Members.Count - 1);
        TerminalLine position;
        if (review.Details)
        {
            var member = review.Members[review.InspectIndex];
            var sourcePath = _providers.For(member.Parent).GetDisplayPath(member.Parent).TrimEnd('/') + "/" + member.Name;
            var targetPath = Path.Join(review.Destination.Path, member.Name);
            // A recovery root names its volume in the heading and its path inside the volume below: the image is on the
            // From line (one quoted path mixing the image, FileCat's "deleted items" and the item misled, the fourth review).
            string volume = review.Recovery && member.Parent.Session is { } number ? number : "";
            string system = volume.Length > 0 ? _recovery.FileSystemOf(member.Parent) ?? "" : "";
            if (review.Recovery) sourcePath = RecoveryItemPath(member.Parent, member.Name);
            var summary = review.Recovery ? RecoveryRootSummary(member.RecoveryDetails) : null;
            var details = new List<(TerminalLine Text, FrameTone Tone)>
            {
                (Fmt.Parts(ArchivesMsg.SourceCapsText,
                    review.Recovery ? ArchivesMsg.RecoveredRootWordsText((member.IsContainer, volume.Length > 0, system.Length > 0) switch
                    {
                        (true, true, true) => RecoveredRoot.FolderInNamedVolume,
                        (true, true, _) => RecoveredRoot.FolderInVolume,
                        (true, _, _) => RecoveredRoot.Folder,
                        (_, true, true) => RecoveredRoot.FileInNamedVolume,
                        (_, true, _) => RecoveredRoot.FileInVolume,
                        _ => RecoveredRoot.File,
                    }, volume, system)
                    : ArchivesMsg.ReviewedRootWordsText(review.Device ? member.IsContainer ? ReviewedRoot.DeviceFolder : ReviewedRoot.DeviceFile
                        : member.Parent.IsFileSystem ? ReviewedRoot.LocalFile
                        : member.IsContainer ? ReviewedRoot.ArchiveFolder : ReviewedRoot.ArchiveMember),
                    member.Ordinal > 0 ? ArchivesMsg.MemberOccurrenceText(member.Ordinal + 1) : null), FrameTone.Muted),
            };
            // Paths and evidence wrap at words and after separators, so an escape such as \u{203A} stays whole.
            int wrap = Math.Max(1, _width - 2);
            // The root's state first: what it is and what of it will be zero-filled, in its own tone.
            if (summary is not null)
                details.InsertRange(0, TerminalText.WordWrap(summary, wrap).Select(line => (line,
                    member.RecoveryDetails is RecoveryEntryTag { State: RecoveryState.Recoverable, Uncertain: false } ? FrameTone.Success
                    : member.RecoveryDetails is RecoveryEntryTag { DeletedFolder: true } or RecoveryEntryTag { State: null }
                        or RecoveryVolumeTag ? FrameTone.Default : FrameTone.Warning)));
            details.AddRange(TerminalText.WordWrap(TerminalText.PathEvidence(sourcePath), wrap)
                .Select(line => ((TerminalLine)line, FrameTone.Default)));
            if (review.Device)
            {
                details.AddRange(TerminalText.WordWrap(Fmt.Gap(ArchivesMsg.ObjectIdLabelText, member.ProviderSourceIdentity is { } id
                    ? TerminalEvidence.OutsideText(id) : ArchivesMsg.ObjectIdUnavailableText), wrap).Select(line => (line, FrameTone.Muted)));
                details.Add((Fmt.Gap(ArchivesMsg.ListedBytesLabelText, member.Kind == EntryKind.Directory
                    ? ArchivesMsg.FolderContentsCheckedAsCopiedText : NumberAlone(member.Size)), FrameTone.Muted));
                // A time in UTC has the same form in every language.
                details.Add((Fmt.Gap(ArchivesMsg.ListedUtcLabelText, member.Modified > 0 && member.Modified <= DateTime.MaxValue.Ticks
                    ? TerminalText.Code(new DateTime(member.Modified, DateTimeKind.Utc).ToString("u", CultureInfo.InvariantCulture))
                    : ArchivesMsg.ObjectIdUnavailableText), FrameTone.Muted));
            }
            // DESTINATION comes before the evidence: a partly lost root's long notes pushed it off a 60x18 screen.
            details.Add((ArchivesMsg.DestinationProposedNameTargetText, FrameTone.Muted));
            details.AddRange(TerminalText.WordWrap(TerminalText.PathEvidence(targetPath), wrap)
                .Select(line => ((TerminalLine)line, FrameTone.Target)));
            // A whole file's state in the success tone; one whose bytes are not all its own, or none, as a warning.
            if (review.Recovery && RecoveryMemberEvidence(member) is { } evidence)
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
                    details.Add((ArchivesMsg.ZeroFilledAtFileOffsetsOffsetText(offset, offset + length - 1, length), FrameTone.Warning));
                if (lossy.ZeroFilled.Count > 4)
                    details.Add((ArchivesMsg.AndMoreRangesText(lossy.ZeroFilled.Count - 4), FrameTone.Warning));
            }
            review.DetailOffset = Math.Clamp(review.DetailOffset, 0, Math.Max(0, details.Count - rows));
            for (int i = 0; i < rows && i + review.DetailOffset < details.Count; i++)
            {
                var (line, tone) = details[i + review.DetailOffset];
                frame.Put(bodyRow + i, 2, line, limit: _width - 2, tone: tone);
            }
            // Named keys: in LANG=C the arrows fall back to ^v and <>, which read as other keys.
            position = WithKeys(TerminalText.InRow(3, ArchivesMsg.RootPositionText(review.InspectIndex + 1, count),
                ArchivesMsg.LinePositionsText(review.DetailOffset + 1, Math.Min(details.Count, review.DetailOffset + rows), details.Count)),
                ArchivesMsg.RootDetailKeys(), wide: 1);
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
                var number = TerminalText.InRow(0, index == review.InspectIndex ? "> " : "  ", DisplayMsg.RowNumberText(index + 1));
                // A recovery root shows its size and, when its bytes are not all its own, its state.
                bool sized = review.Recovery && member.Kind == EntryKind.File && member.Size >= 0;
                var facts = TerminalText.InRow(1, sized ? LocalizedText.Of(MessageArg.Size(member.Size, SizeStyle.Binary)) : null,
                    review.Recovery ? RecoveryRootState(member.RecoveryDetails) : null);
                int gap = sized ? 2 : 1;
                string cut = TerminalText.TailCell(TerminalText.PathEvidence(path) + (member.Kind == EntryKind.Directory ? "/" : ""),
                    Math.Max(4, _width - TerminalText.Width(number.Text) - 1 - (facts.Text.Length == 0 ? 0 : gap + TerminalText.Width(facts.Text))));
                frame.Put(bodyRow + i, 0, TerminalText.InRow(gap, TerminalText.InRow(1, number, cut), facts),
                    limit: _width, tone: index == review.InspectIndex ? FrameTone.Mark
                        : RecoveryStateWarns(member.RecoveryDetails) || review.Recovery && RecoveryHoldsDamage(member.RecoveryDetails)
                            ? FrameTone.Warning : FrameTone.Default);
            }
            position = WithKeys(ArchivesMsg.RootsShownText(Math.Min(count, review.Offset + 1), Math.Min(count, review.Offset + rows), count),
                ArchivesMsg.RootListKeys(), wide: 3);
        }
        var policy = folders > 0
            ? review.Conflicts == ConflictPolicy.Ask
                ? FitKeys(_width, ArchivesMsg.ExistingFilesAskOperationsFoldersMerge())
                : FitKeys(_width, ArchivesMsg.ExistingFilesSkipFoldersMergeInto())
            : review.Conflicts == ConflictPolicy.Ask
                ? FitKeys(_width, ArchivesMsg.ExistingNamesAskJobWaitsOperations())
                : FitKeys(_width, ArchivesMsg.ExistingNamesSkipExistingItemsStay());
        frame.Put(policyRow, 0, policy, tone: FrameTone.Mark);
        frame.Put(policyRow + 1, 0, position, limit: _width, tone: FrameTone.Muted);
        for (int i = 0; i < shown; i++)
            frame.Put(policyRow + 2 + i, 0, verdictLines[i], limit: _width,
                tone: review.Problem is not null ? FrameTone.Warning : FrameTone.Success);
        // One name per key: F3 opens Details and returns to the List; F2 says what it changes.
        // In the details, Esc returns to the list as F3 does (M-56).
        frame.Put(_height - 1, 0, FitKeys(_width, review.Details ? ArchivesMsg.CopyOutDetailKeys(review.What)
            : ArchivesMsg.CopyOutKeys(review.What)), tone: FrameTone.Accent);
    }

    /// <summary>
    /// Partly lost and uncertain files the recovery would copy, said before Enter: the roots themselves and the files
    /// inside folder and volume roots (a folder's contents were invisible before, the second review's H1).
    /// </summary>
    private LocalizedText? RecoveryRootCaution(IReadOnlyList<ItemRef> members)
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
        return FitKeys(_width,
        [
            ArchivesMsg.CautionSentenceText(Fmt.Clauses(partial == 0 ? null : ArchivesMsg.FilesPartlyLostText(partial),
                incomplete == 0 ? null : ArchivesMsg.FilesIncompleteText(incomplete),
                uncertain == 0 ? null : ArchivesMsg.FilesUncertainText(uncertain))),
            ArchivesMsg.CautionSentenceText(PlainList(partial == 0 ? null : ArchivesMsg.CountPartlyLostText(partial),
                incomplete == 0 ? null : ArchivesMsg.CountIncompleteText(incomplete),
                uncertain == 0 ? null : ArchivesMsg.CountUncertainText(uncertain))),
        ]);
    }

    /// <summary>A quoted path that keeps its end when too wide (H-12): its middle is cut with '…', never its last name.</summary>
    private static string QuotedTail(string path, int cells) => TerminalText.ReviewPath(path, Math.Max(4, cells));
}
