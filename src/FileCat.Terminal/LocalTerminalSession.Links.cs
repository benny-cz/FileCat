using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Operations;
using FileCat.Core.Resources;

namespace FileCat.Terminal;

/// <summary>
/// Create link (L-68, FAR's Alt+F6): a reviewed symbolic or hard link (a junction too, on Windows) in the TARGET folder to
/// each focused or marked local file or folder. The review lists every link and what it points to, planned off the
/// terminal loop by the desktop's link planner, which says what the link's drive, the target's drive and the target's type
/// allow; Enter submits the shared Create link job, whose links Undo removes while they are unchanged. One item's link
/// takes the name typed; several keep their targets' names.
/// </summary>
internal sealed partial class LocalTerminalSession
{
    private sealed class LinkReview(ItemRef[] items, ListingModel origin, Location source, ListingModel target, Location destination)
    {
        internal readonly ItemRef[] Items = items;
        internal readonly ListingModel Origin = origin, Target = target;
        internal readonly Location Source = source, Destination = destination;
        internal readonly int SourceGeneration = origin.Generation, TargetGeneration = target.Generation;
        internal readonly long MarkRevision = origin.MarkRevision;
        internal LinkKind Kind = LinkKind.Symbolic;
        internal bool Relative;
        internal int Generation, Offset, PageRows = 1;
        internal bool Computing;
        internal IReadOnlyList<LinkPreview>? Rows;
        internal string? Problem;
        internal CancellationTokenSource? Stop;
    }

    private LinkReview? _link;

    /// <summary>The kinds F2 steps through: symbolic and hard links, and junctions on Windows.</summary>
    private static readonly LinkKind[] LinkKinds = OperatingSystem.IsWindows()
        ? [LinkKind.Symbolic, LinkKind.Hard, LinkKind.Junction] : [LinkKind.Symbolic, LinkKind.Hard];

    private const string LinkRefused = "Links are made between local folders: the items in the ACTIVE panel, the links in the TARGET folder.";

    private void OpenLinkReview() => OpenLinkReview(pathChecked: false);

    private void OpenLinkReview(bool pathChecked)
    {
        if (ExitPending()) return;
        if (Active.Location is not { IsFileSystem: true } source || InArchive(Active) ||
            Target.Location is not { IsFileSystem: true } destination || InArchive(Target))
        { _status = LinkRefused; return; }
        if (WaitForListing(OpenLinkReview)) return;
        var items = Active.GetSelection(includeHiddenMarks: false)
            .Where(item => item.Kind is EntryKind.File or EntryKind.Directory).ToArray();
        if (items.Length == 0) { _status = "Mark or focus the files and folders to link to."; return; }
        if (items.Length > MaxBulkRename) { _status = $"Link at most {UiCount(MaxBulkRename)} items at a time."; return; }
        // The TARGET folder's refusal stats its path: read off the loop, and the review opens when it passes.
        if (!pathChecked) { WhenPanelPathAllowed(destination.Path, () => OpenLinkReview(pathChecked: true), LinkRefused); return; }
        var review = _link = new LinkReview(items, Active, source, Target, destination);
        // One link takes a name of its own, which starts as its target's; several keep their targets' names.
        if (items.Length == 1) SetRenameField(_field, items[0].Name, whole: true);
        else _field.Set("", 255);
        _page = Page.LinkReview;
        RecomputeLinkPreview(review, typed: false);
    }

    /// <summary>The links planned off the loop, where the drives' and the targets' facts are read; typing pauses first.</summary>
    private void RecomputeLinkPreview(LinkReview review, bool typed = true)
    {
        int generation = ++review.Generation;
        CancelWork(review.Stop);
        var stop = review.Stop = new CancellationTokenSource();
        review.Rows = null;
        review.Problem = null;
        review.Computing = true;
        string? name = review.Items.Length == 1 ? FieldText : null;
        var options = new LinkOptions(review.Kind, review.Relative && review.Kind == LinkKind.Symbolic);
        var files = _jobs.FileOperations;
        var paths = _paths;
        var token = stop.Token;
        _ = Task.Run(async () =>
        {
            IReadOnlyList<LinkPreview>? rows = null;
            string? problem = null;
            try
            {
                if (typed) await Task.Delay(RenamePreviewPause, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (name is not null && (TerminalText.ControlNameProblem(name) ?? PathUtil.ValidateNewName(name)) is { } bad)
                    problem = bad;
                else if (paths.Refusal(review.Destination.Path) is { } refusal) problem = refusal;
                else if (options.Kind == LinkKind.Symbolic && files.CanCreateSymbolicLinks == false)
                    problem = "Creating symbolic links requires Developer Mode or administrator rights. A junction works for " +
                        "folders on local drives, and a hard link for files on the same drive: F2 changes the kind.";
                else
                {
                    var volumes = new Dictionary<string, VolumeInfo>(PathUtil.SafetyComparer);
                    VolumeInfo VolumeOf(string path)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!volumes.TryGetValue(path, out var volume)) volumes[path] = volume = files.GetVolumeInfo(path);
                        return volume;
                    }
                    rows = LinkPlanner.Preview(review.Items, review.Destination.Path, name is null ? null : [name], options,
                        VolumeOf, path => files.TryGetInfo(path) is not null);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { problem = error.Message; }
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_link, review) || generation != review.Generation) return;
                review.Rows = rows;
                review.Problem = problem;
                review.Computing = false;
                Changed?.Invoke();
            });
        });
    }

    /// <summary>The panels, their folders and the selection as the review planned them.</summary>
    private bool LinkReviewCurrent(LinkReview review) =>
        ReferenceEquals(_link, review) && IsLive(Page.LinkReview) &&
        ReferenceEquals(Active, review.Origin) && Active.Location == review.Source &&
        Active.Generation == review.SourceGeneration && Active.MarkRevision == review.MarkRevision &&
        ReferenceEquals(Target, review.Target) && Target.Location == review.Destination &&
        Target.Generation == review.TargetGeneration;

    private void LinkReviewKey(KeyChord key, string? text)
    {
        if (_link is not { } review) { ClosePage(Page.LinkReview); return; }
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseLinkReview(); _status = "No link was created."; return; }
        if (key.Mods == KeyMods.None)
            switch (key.Key)
            {
                case "F2":
                    review.Kind = LinkKinds[(Array.IndexOf(LinkKinds, review.Kind) + 1) % LinkKinds.Length];
                    RecomputeLinkPreview(review, typed: false);
                    return;
                case "F3" when review.Kind == LinkKind.Symbolic:
                    review.Relative = !review.Relative;
                    RecomputeLinkPreview(review, typed: false);
                    return;
                case "PageUp": review.Offset = Math.Max(0, review.Offset - review.PageRows); return;
                case "PageDown": review.Offset += review.PageRows; return;
                case "Enter": SubmitLinks(review); return;
            }
        // One link's name edits like a shell line; several keep their names.
        if (review.Items.Length == 1 && Edit(key, text)) RecomputeLinkPreview(review);
    }

    /// <summary>Whether Enter would create the links now: planned, and every one can be created.</summary>
    private bool LinksReady => _link is { Computing: false, Problem: null, Rows: { Count: > 0 } rows } &&
        rows.All(row => row.Problem is null);

    private void SubmitLinks(LinkReview review)
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        // While the links are planned an Enter does nothing; C-01's guard asks first once the plan shows.
        if (review.Computing || review.Problem is not null || review.Rows is not { Count: > 0 } rows) return;
        if (rows.Any(row => row.Problem is not null)) return;
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost) return;
            if (!LinkReviewCurrent(review)) { review.Problem = "A panel or selection changed; press Esc and review again."; return; }
            try
            {
                var job = _jobs.SubmitWithRegistration(new JobRequest
                {
                    Kind = JobKind.CreateLink,
                    Sources = review.Items,
                    Destination = review.Destination,
                    NewNames = rows.Select(row => Path.GetFileName(row.LinkPath)).ToList(),
                    Link = new LinkOptions(review.Kind, review.Relative && review.Kind == LinkKind.Symbolic),
                }, accepted => _origins.TryAdd(accepted, (review.Origin, review.Source, review.MarkRevision)));
                StatusEvidence($"{job.ShortId} creates {Many(rows.Count, LinkPlanner.KindName(review.Kind))} in " +
                    $"{TerminalText.PathEvidence(review.Destination.Path)}. F12 shows it; Ctrl+Z reviews an Undo.");
                CloseLinkReview();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { review.Problem = error.Message; }
        }
    }

    private void CloseLinkReview()
    {
        DropLinkReview();
        ClosePage(Page.LinkReview);
    }

    /// <summary>Releases the review: its planning stops, and its name field is cleared.</summary>
    private void DropLinkReview()
    {
        if (_link is { } review) CancelWork(review.Stop);
        _link = null;
        _field.Set("");
    }

    private void DrawLinkReview(TerminalFrame frame)
    {
        if (_link is not { } review) return;
        string kind = LinkPlanner.KindName(review.Kind);
        frame.Put(0, 0, "=^.^=  CREATE " + (review.Items.Length == 1 ? kind : kind + "s").ToUpperInvariant(), true,
            tone: FrameTone.Accent);
        const string Items = "ITEMS IN ", Links = "LINKS IN ";
        int pathWidth = Math.Max(1, _width - 1 - Items.Length);
        frame.Put(1, 0, Items + TerminalText.ReviewCell(TerminalText.PathEvidence(review.Source.Path), pathWidth), limit: _width);
        frame.Put(2, 0, Links + TerminalText.ReviewCell(TerminalText.PathEvidence(review.Destination.Path), pathWidth),
            limit: _width, tone: FrameTone.Target);
        string stored = review.Kind != LinkKind.Symbolic ? ""
            : review.Relative ? "; targets stored relative to the link (F3: absolute)" : "; targets stored absolute (F3: relative)";
        frame.Put(3, 0, "KIND  " + kind + " (F2 changes it)" + stored, limit: _width, tone: FrameTone.Accent);
        int listTop = 5;
        if (review.Items.Length == 1)
        {
            PutField(frame, 5, "Link name > ");
            listTop = 7;
        }
        int listBottom = _height - 4;
        if (review.Rows is not { } rows)
        {
            if (review.Computing) frame.Put(listTop, 0, "Planning the links" + TerminalGlyphs.Ellipsis, limit: _width, tone: FrameTone.Muted);
        }
        else
            review.PageRows = PutRootList(frame, listTop, listBottom, rows.Count, ref review.Offset, index =>
            {
                var row = rows[index];
                string shown = TerminalText.NameEvidence(Path.GetFileName(row.LinkPath)) + " " + TerminalText.Arrow + " " +
                    TerminalText.PathEvidence(row.TargetText);
                return row.Problem is { } problem ? ("! " + shown + "  " + TerminalText.Evidence(problem), FrameTone.Warning)
                    : ("  " + shown, FrameTone.Default);
            });
        int problems = review.Rows?.Count(row => row.Problem is not null) ?? 0;
        string verdict = review.Problem is { } reviewProblem ? TerminalText.Evidence(reviewProblem)
            : review.Computing ? ""
            : problems > 0 ? $"{Many(problems, "link")} cannot be created as planned; nothing is created until every one can."
            : $"{Many(review.Rows?.Count ?? 0, kind)} will be created. Enter creates; Undo removes each while it is unchanged.";
        if (verdict.Length > 0)
            PutMessage(frame, _height - 3, 2, verdict, problems > 0 || review.Problem is not null ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            "Enter Create  F2 Kind  F3 Relative  PgUp/PgDn List  Esc Cancel",
            "Enter Create  F2 Kind  F3 Relative  Esc Cancel",
            "Enter Create  F2 Kind  Esc Cancel"), tone: FrameTone.Accent);
    }
}
