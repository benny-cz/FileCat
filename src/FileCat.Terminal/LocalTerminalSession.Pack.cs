using FileCat.Archives.Writing;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>Alt+F5 reviews a new, unencrypted archive through the qualified native writer route.</summary>
internal sealed partial class LocalTerminalSession
{
    private sealed record PackFormat(string Name, string Suffix, ArchiveWriteProfile Profile);

    private static readonly PackFormat[] PackFormats =
    [
        new("ZIP", ".zip", new(ArchiveWriteFormat.Zip)),
        new("TAR", ".tar", new(ArchiveWriteFormat.Tar)),
        new("TAR + gzip", ".tar.gz", new(ArchiveWriteFormat.TarGzip)),
        new("TAR + bzip2", ".tar.bz2", new(ArchiveWriteFormat.TarBzip2)),
        new("TAR + Zstandard", ".tar.zst", new(ArchiveWriteFormat.TarZstd)),
        new("7z", ".7z", ArchiveWriteProfile.ForSevenZip()),
        new("RAR5", ".rar", ArchiveWriteProfile.ForRar5()),
        new("gzip file", ".gz", new(ArchiveWriteFormat.Gzip)),
        new("bzip2 file", ".bz2", new(ArchiveWriteFormat.Bzip2)),
        new("Zstandard file", ".zst", new(ArchiveWriteFormat.Zstd)),
    ];

    private sealed record PackProbe(string Path, DestinationPathReview Folder,
        IReadOnlyDictionary<string, SourcePathReview> ExpectedRoots, bool Available, string? Reason);

    private sealed class PackReview(ItemRef[] sources, ListingModel origin, Location source, int sourceGeneration,
        long markRevision, ListingModel target, Location destination, int targetGeneration)
    {
        internal ItemRef[] Sources { get; } = sources;
        internal ListingModel Origin { get; } = origin;
        internal Location Source { get; } = source;
        internal int SourceGeneration { get; } = sourceGeneration;
        internal long MarkRevision { get; } = markRevision;
        internal ListingModel Target { get; } = target;
        internal Location Destination { get; } = destination;
        internal int TargetGeneration { get; } = targetGeneration;
        internal int FormatIndex;
        internal int ProbeGeneration;
        internal CancellationTokenSource? ProbeStop;
        internal PackProbe? Probe;
        internal string? Problem;
        internal int StatusOffset;
        internal bool Details;
        internal int InspectIndex, DetailOffset;
        internal PackFormat Format => PackFormats[FormatIndex];
    }

    private PackReview? _pack;

    private bool PackReviewCurrent(PackReview review) =>
        ReferenceEquals(_pack, review) && IsLive(Page.PackReview) &&
        ReferenceEquals(Active, review.Origin) && Active.Location == review.Source &&
        Active.Generation == review.SourceGeneration && Active.MarkRevision == review.MarkRevision &&
        Active.State == ListingState.Complete && !Active.IsRefreshing && Active.Issues.Count == 0 &&
        ReferenceEquals(Target, review.Target) && Target.Location == review.Destination &&
        Target.Generation == review.TargetGeneration && Target.State == ListingState.Complete &&
        !Target.IsRefreshing && Target.Issues.Count == 0;

    private void OpenPackReview() => OpenPackReview(targetChecked: false);

    private void OpenPackReview(bool targetChecked)
    {
        if (ExitPending()) return;
        if (WaitForListing(OpenPackReview)) return;
        if (InArchive(Active)) { _status = "Pack local files and folders; leave this archive first."; return; }
        const string Refused = "Pack into an ordinary folder in the TARGET panel.";
        if (Active.Location is not { IsFileSystem: true } source || Target.Location is not { IsFileSystem: true } destination)
        { _status = Refused; return; }
        // TARGET's refusal stats its path: read off the loop, and the review opens when it passes (review round 3, pages #3).
        if (!targetChecked) { WhenPanelPathAllowed(destination.Path, () => OpenPackReview(targetChecked: true), Refused); return; }
        if (Active.MarkedCount > 4096)
        { _status = "Pack review accepts up to 4,096 marked roots at once. Narrow the marks and retry."; return; }

        var selected = Active.GetSelection(includeHiddenMarks: false);
        ItemRef[] roots;
        try { roots = selected.ToArray(); }
        finally { (selected as IDisposable)?.Dispose(); }
        if (roots.Length == 0) { _status = "Mark or focus local files and folders to pack."; return; }
        if (roots.Any(item => item.Kind is not (EntryKind.File or EntryKind.Directory) ||
            item.Flags.HasFlag(EntryFlags.Link) || item.FileSystemPath is null))
        { _status = "Pack ordinary files and folders; a link or special item is selected."; return; }
        if (roots.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != roots.Length)
        { _status = "Two selected roots have the same name; pack them from their own folders."; return; }

        var review = _pack = new PackReview(roots, Active, source, Active.Generation, Active.MarkRevision,
            Target, destination, Target.Generation);
        string stem = roots.Length == 1 ? roots[0].IsContainer ? roots[0].Name : NameParts.GetStem(roots[0].Name)
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(source.Path));
        if (string.IsNullOrEmpty(stem)) stem = "archive";
        string suggested = stem + review.Format.Suffix;
        if (System.Text.Encoding.UTF8.GetByteCount(suggested) > 255) suggested = "archive" + review.Format.Suffix;
        _field.Set(suggested, 255, 0, suggested.Length - review.Format.Suffix.Length);
        _page = Page.PackReview;
        ProbePack();
    }

    private void ProbePack()
    {
        if (_pack is not { } review) return;
        CancelPackProbe(review);
        int generation = ++review.ProbeGeneration;
        review.Probe = null;
        review.Problem = null;
        review.StatusOffset = 0;
        string name = FieldText;
        string? problem = PathUtil.ValidateNewName(name) ?? TerminalText.ControlNameProblem(name);
        if (problem is null && System.Text.Encoding.UTF8.GetByteCount(name) > 255)
            problem = "This archive name exceeds 255 UTF-8 bytes.";
        if (problem is null && !name.EndsWith(review.Format.Suffix, StringComparison.OrdinalIgnoreCase))
            problem = "This format needs a filename ending in " + review.Format.Suffix + ".";
        if (problem is null && ArchiveStandalone.IsStandalone(review.Format.Profile.Format) &&
            (review.Sources.Length != 1 || review.Sources[0].Kind != EntryKind.File))
            problem = "A compressed file holds exactly one ordinary file. Choose TAR + compression for several roots or a folder.";
        if (problem is null && ArchiveStandalone.IsStandalone(review.Format.Profile.Format) &&
            name.EndsWith(".tar" + review.Format.Suffix, StringComparison.OrdinalIgnoreCase))
            problem = "That name describes a TAR archive. Choose TAR + compression for a .tar" + review.Format.Suffix + " file.";
        if (problem is not null) { review.Problem = problem; return; }

        string path = Path.Join(review.Destination.Path, name);
        if (review.Sources.Any(item => PathUtil.IsSameOrUnder(path, item.FileSystemPath!)))
        { review.Problem = "The archive cannot be created inside a folder being packed."; return; }
        var stop = review.ProbeStop = new CancellationTokenSource();
        _ = ProbePackAsync(review, generation, path, review.Format.Profile, stop);
    }

    private async Task ProbePackAsync(PackReview review, int generation, string path, ArchiveWriteProfile profile,
        CancellationTokenSource stop)
    {
        PackProbe? probe = null;
        string? problem = null;
        try
        {
            await Task.Delay(100, stop.Token).ConfigureAwait(false);
            probe = await Task.Run(() =>
            {
                stop.Token.ThrowIfCancellationRequested();
                if (_paths.Refusal(path) is { } refusal) throw new IOException(refusal);
                var folder = DestinationPathReview.Capture(review.Destination.Path, _jobs.FileOperations,
                    stop.Token.ThrowIfCancellationRequested);
                var expected = new Dictionary<string, SourcePathReview>(StringComparer.Ordinal);
                foreach (var item in review.Sources)
                {
                    stop.Token.ThrowIfCancellationRequested();
                    if (item.FileSystemPath is not { } source ||
                        !SourcePathReview.MatchesSelectionMetadata(item, _jobs.FileOperations))
                        throw new IOException("A selected source changed since it was listed. Refresh it and review again.");
                    var observed = SourcePathReview.Capture(source, _jobs.FileOperations,
                        stop.Token.ThrowIfCancellationRequested) ??
                        throw new IOException("A selected source disappeared. Refresh it and review again.");
                    if (observed.Info.IsDirectory != item.IsContainer)
                        throw new IOException("A selected source changed type. Refresh it and review again.");
                    expected.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)), observed);
                }
                if (_jobs.FileOperations.TryGetInfo(path) is not null)
                    throw new IOException("That archive name already exists. Choose a new name before packing.");
                var state = ArchiveMutationHost.Availability(_jobs, new ArchivePlan(path, null, [], Profile: profile));
                stop.Token.ThrowIfCancellationRequested();
                return new PackProbe(path, folder, expected, state.Available, state.Reason);
            }, stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        { problem = ex.Message; }
        finally
        {
            _owner.TryPost(() =>
            {
                if (_pack == review && review.ProbeGeneration == generation && IsLive(Page.PackReview))
                {
                    review.Probe = probe;
                    review.Problem = problem;
                    if (ReferenceEquals(review.ProbeStop, stop)) review.ProbeStop = null;
                    Changed?.Invoke();
                }
                stop.Dispose();
            }, stop.Dispose);
        }
    }

    private void PackReviewKey(KeyChord key, string? text)
    {
        if (_pack is not { } review) { ClosePage(Page.PackReview); return; }
        // Esc goes back one level (M-56): from the details to the review, which keeps its typed name; from the review, out.
        if (key == new KeyChord("Escape", KeyMods.None)) { if (review.Details) review.Details = false; else ClosePackReview(); return; }
        if (key == new KeyChord("F3", KeyMods.None))
        { review.Details = !review.Details; review.DetailOffset = 0; return; }
        if (review.Details)
        {
            if (key == new KeyChord("Left", KeyMods.None))
            { review.InspectIndex = Math.Max(0, review.InspectIndex - 1); review.DetailOffset = 0; }
            else if (key == new KeyChord("Right", KeyMods.None))
            { review.InspectIndex = Math.Min(review.Sources.Length - 1, review.InspectIndex + 1); review.DetailOffset = 0; }
            else if (key == new KeyChord("Up", KeyMods.None)) review.DetailOffset = Math.Max(0, review.DetailOffset - 1);
            else if (key == new KeyChord("Down", KeyMods.None)) review.DetailOffset++;
            else if (key == new KeyChord("PageUp", KeyMods.None)) review.DetailOffset = Math.Max(0, review.DetailOffset - 4);
            else if (key == new KeyChord("PageDown", KeyMods.None)) review.DetailOffset += 4;
            else if (key == new KeyChord("Enter", KeyMods.None)) review.Details = false;
            return; // A detail cannot edit the archive name or submit a job.
        }
        if (key == new KeyChord("PageDown", KeyMods.None)) { review.StatusOffset += 3; return; }
        if (key == new KeyChord("PageUp", KeyMods.None)) { review.StatusOffset = Math.Max(0, review.StatusOffset - 3); return; }
        if (key == new KeyChord("F2", KeyMods.None))
        {
            string name = FieldText;
            string previousSuffix = review.Format.Suffix;
            bool wasStandalone = ArchiveStandalone.IsStandalone(review.Format.Profile.Format);
            review.FormatIndex = (review.FormatIndex + 1) % PackFormats.Length;
            bool standalone = ArchiveStandalone.IsStandalone(review.Format.Profile.Format);
            string stem = name.EndsWith(previousSuffix, StringComparison.OrdinalIgnoreCase)
                ? name[..^previousSuffix.Length] : name;
            if (review.Sources is [{ Kind: EntryKind.File } source])
            {
                if (standalone && !wasStandalone) stem = source.Name;
                else if (wasStandalone && !standalone) stem = NameParts.GetStem(source.Name);
            }
            _field.Set(stem + review.Format.Suffix, 255);
            ProbePack();
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (!CanAccept) { _sizeBlockedApproval = true; return; }
            if (review.Probe is not { } probe) { review.Problem ??= "Checking this archive target" + TerminalGlyphs.Ellipsis; return; }
            if (!probe.Available) { review.Problem = probe.Reason ?? "This archive writer is unavailable here."; return; }
            lock (_admission)
            {
                if (_exitWhenIdle || _foregroundLost) return;
                if (!PackReviewCurrent(review))
                { review.Problem = "A panel or selection changed; press Esc and review again."; return; }
                try
                {
                    if (!probe.Folder.Matches(_jobs.FileOperations, () => { }))
                    { review.Problem = "The destination folder changed; press Esc and review again."; return; }
                    if (_jobs.FileOperations.TryGetInfo(probe.Path) is not null)
                    { review.Problem = "That archive name now exists. Choose a new name."; return; }
                    bool standalone = ArchiveStandalone.IsStandalone(review.Format.Profile.Format);
                    var changes = review.Sources.Select(item => new ArchiveChange(
                        item.Kind == EntryKind.Directory ? ArchiveChangeKind.AddFolder : ArchiveChangeKind.AddFile,
                        standalone ? ArchiveStandalone.MemberName : item.Name, item.FileSystemPath)).ToArray();
                    var plan = ArchiveMutationHost.PlanNew(probe.Path, changes, review.Format.Profile, probe.ExpectedRoots);
                    var state = ArchiveMutationHost.Availability(_jobs, plan, fresh: true);
                    if (!state.Available) { review.Problem = state.Reason ?? "This archive writer is unavailable here."; return; }
                    var job = ArchiveMutationHost.Submit(_jobs, plan,
                        $"Create {review.Format.Name} archive {Path.GetFileName(probe.Path)}",
                        register: queued => _origins.TryAdd(queued, (review.Origin, review.Source, review.MarkRevision)));
                    StatusEvidence($"{job.ShortId} packs {Many(changes.Length, "root")} into {TerminalText.PathEvidence(probe.Path)}. F12 shows it.");
                    ClosePackReview();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                { review.Problem = ex.Message; }
            }
            return;
        }
        string before = FieldText;
        Edit(key, text);
        if (FieldText != before) ProbePack();
    }

    private void ClosePackReview()
    {
        if (_pack is { } review) CancelPackProbe(review);
        _pack = null;
        ClosePage(Page.PackReview);
    }

    private static void CancelPackProbe(PackReview review)
    {
        var stop = review.ProbeStop;
        review.ProbeStop = null;
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { } // The completed probe may have disposed its token before its owner post ran.
    }

    private void DrawPackReview(TerminalFrame frame)
    {
        if (_pack is not { } review) return;
        if (review.Details) { DrawPackPaths(frame, review); return; }
        frame.Put(0, 0, "=^.^=  PACK / NEW ARCHIVE", true, tone: FrameTone.Accent);
        frame.Put(2, 0, "From    " + TerminalText.TailCell(TerminalText.PathEvidence(review.Source.Path), Math.Max(10, _width - 9)));
        frame.Put(3, 0, "Into    " + TerminalText.TailCell(TerminalText.PathEvidence(review.Destination.Path), Math.Max(10, _width - 9)),
            tone: FrameTone.Target);
        frame.Put(4, 0, $"Roots   {UiCount(review.Sources.Length)} selected; {Many(review.Sources.Count(item => item.Kind == EntryKind.Directory), "folder")}." +
            (review.Origin.GetMarkStats().HiddenByFilter > 0 ? " Hidden marks stay out." : ""), tone: FrameTone.Mark);
        frame.Put(6, 0, FitKeys(_width, "Format  " + review.Format.Name + "   F2 cycles formats; availability is checked below",
            "Format  " + review.Format.Name + "   F2 next format"), tone: FrameTone.Accent);
        PutField(frame, 8, "Name > ");
        int rows = Math.Max(1, _height - 17);
        for (int i = 0; i < Math.Min(rows, review.Sources.Length); i++)
        {
            var item = review.Sources[i];
            frame.Put(10 + i, 2, TerminalText.Evidence(item.Name) + (item.IsContainer ? "/" : ""),
                tone: item.IsContainer ? FrameTone.Target : FrameTone.Default);
        }
        if (review.Sources.Length > rows) frame.Put(10 + rows, 2, $"… and {UiCount(review.Sources.Length - rows)} more", tone: FrameTone.Muted);
        frame.Put(_height - 6, 0, _width < 80 ? "New name only. Sources stay; worker stages and verifies." :
            "New name only. Sources stay; the worker stages and verifies before publication.",
            tone: FrameTone.Muted);
        bool current = PackReviewCurrent(review);
        string verdict = (current ? review.Problem : "A panel or selection changed; press Esc and review again.") ?? review.Probe switch
        {
            null => "Checking target and worker" + TerminalGlyphs.Ellipsis,
            { Available: false } probe => probe.Reason ?? "This archive writer is unavailable here.",
            _ => "Ready to pack this exact selection.",
        };
        var lines = TerminalText.WordWrap(TerminalText.Evidence(verdict), Math.Max(1, _width)).ToArray();
        review.StatusOffset = Math.Min(review.StatusOffset, Math.Max(0, lines.Length - 4));
        FrameTone tone = !current || review.Problem is not null || review.Probe is { Available: false }
            ? FrameTone.Warning : review.Probe is null ? FrameTone.Muted : FrameTone.Success;
        for (int i = 0; i < 4 && review.StatusOffset + i < lines.Length; i++)
            frame.Put(_height - 5 + i, 0, lines[review.StatusOffset + i], tone: tone);
        if (lines.Length > 4)
            frame.Put(_height - 6, 0, $"Writer detail {review.StatusOffset + 1}-{Math.Min(lines.Length, review.StatusOffset + 4)}" +
                $"/{lines.Length}  PgUp/PgDn scroll", tone: FrameTone.Warning);
        frame.Put(_height - 1, 0, current && review.Problem is null && review.Probe is { Available: true }
            ? FitKeys(_width, "Enter Pack  F2 Format  F3 Paths  PgUp/PgDn Detail  Ctrl+U Clear  Esc Cancel",
                "Enter Pack  F2 Format  F3 Paths  Esc Cancel")
            : FitKeys(_width, "Pack unavailable  F2 Format  F3 Paths  PgUp/PgDn Detail  Ctrl+U Clear  Esc Cancel",
                "Pack unavailable  F2 Format  F3 Paths  Esc Cancel"), tone: FrameTone.Accent);
    }

    private void DrawPackPaths(TerminalFrame frame, PackReview review)
    {
        review.InspectIndex = Math.Clamp(review.InspectIndex, 0, review.Sources.Length - 1);
        var source = review.Sources[review.InspectIndex];
        frame.Put(0, 0, $"=^.^=  PACK / ROOT {UiCount(review.InspectIndex + 1)}/{UiCount(review.Sources.Length)}", true,
            tone: FrameTone.Accent);
        frame.Put(1, 0, FitKeys(_width,
            "Exact selected source and proposed archive target; Enter/Esc returns to Pack.",
            "Exact source and archive target. Enter/F3/Esc returns."), tone: FrameTone.Muted);
        var details = new List<(string Text, FrameTone Tone)>
        {
            ($"{(source.IsContainer ? "Folder" : "File")} {UiCount(review.InspectIndex + 1)}/{UiCount(review.Sources.Length)}", FrameTone.Mark),
            ("SOURCE · selected original", FrameTone.Muted),
        };
        details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(source.FileSystemPath!), _width - 2)
            .Select(line => (line, FrameTone.Default)));
        details.Add(("DESTINATION · proposed archive in TARGET", FrameTone.Muted));
        details.AddRange(TerminalText.Wrap(TerminalText.PathEvidence(Path.Join(review.Destination.Path, FieldText)), _width - 2)
            .Select(line => (line, FrameTone.Target)));
        details.Add(($"Format {review.Format.Name}; the original remains after Pack.", FrameTone.Muted));
        int rows = Math.Max(1, _height - 4);
        review.DetailOffset = Math.Clamp(review.DetailOffset, 0, Math.Max(0, details.Count - rows));
        for (int i = 0; i < rows && i + review.DetailOffset < details.Count; i++)
        {
            var (line, tone) = details[i + review.DetailOffset];
            frame.Put(2 + i, 2, line, limit: _width - 2, tone: tone);
        }
        frame.Put(_height - 2, 0, $"Root {UiCount(review.InspectIndex + 1)}/{UiCount(review.Sources.Length)}   Lines " +
            $"{UiCount(review.DetailOffset + 1)}-{UiCount(Math.Min(details.Count, review.DetailOffset + rows))}/{UiCount(details.Count)}",
            tone: FrameTone.Muted);
        // Esc returns to the review from its details, as Enter and F3 do (M-56).
        frame.Put(_height - 1, 0, FitKeys(_width,
            "Left/Right Root  Up/Down/PgUp/PgDn Scroll  Enter/F3/Esc Review",
            "Arrows Root/Scroll  F3/Esc Review"), tone: FrameTone.Accent);
    }
}
