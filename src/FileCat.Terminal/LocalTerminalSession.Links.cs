using FileCat.Core.Commands;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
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
        internal LocalizedText? Problem;
        internal CancellationTokenSource? Stop;
    }

    private LinkReview? _link;

    /// <summary>The kinds F2 steps through: symbolic and hard links, and junctions on Windows.</summary>
    private static readonly LinkKind[] LinkKinds = OperatingSystem.IsWindows()
        ? [LinkKind.Symbolic, LinkKind.Hard, LinkKind.Junction] : [LinkKind.Symbolic, LinkKind.Hard];

    private static LocalizedText LinkRefused => OperationsMsg.LinkRefusedText;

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
        if (items.Length == 0) { _status = OperationsMsg.MarkFocusFilesFoldersToLinkText; return; }
        if (items.Length > MaxBulkRename) { _status = OperationsMsg.LinkAtMostCountItemsAtText(MaxBulkRename); return; }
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
            LocalizedText? problem = null;
            try
            {
                if (typed) await Task.Delay(RenamePreviewPause, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (name is not null && (TerminalText.ControlNameProblem(name) ?? PathUtil.ValidateNewName(name)) is { } bad)
                    problem = bad;
                else if (paths.Refusal(review.Destination.Path) is { } refusal) problem = refusal;
                else if (options.Kind == LinkKind.Symbolic && files.CanCreateSymbolicLinks == false)
                    problem = OperationsMsg.CreatingSymbolicLinksRequiresDeveloperModeText();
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
            { problem = ErrorText.ForPeople(error); }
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
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseLinkReview(); _status = OperationsMsg.NoLinkCreatedText; return; }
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
            if (!LinkReviewCurrent(review)) { review.Problem = OperationsMsg.PanelSelectionChangedPressEscReviewText(); return; }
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
                _status = OperationsMsg.CreatingLinksText(review.Kind, job.ShortId, rows.Count, TerminalEvidence.Path(review.Destination.Path));
                CloseLinkReview();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            { review.Problem = ErrorText.ForPeople(error); }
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
        frame.PutTitle(review.Items.Length == 1 ? OperationsMsg.CreateLinkTitleText(review.Kind) : OperationsMsg.CreateLinksTitleText(review.Kind));
        LocalizedText items = OperationsMsg.LinkItemsInText, links = OperationsMsg.LinksInText;
        int column = Widest(items, links) + 1;
        PutPathFact(frame, 1, items, column, review.Source.Path);
        PutPathFact(frame, 2, links, column, review.Destination.Path, FrameTone.Target);
        frame.Put(3, 0, Fmt.Gap(OperationsMsg.LinkKindLabelText, Fmt.Clauses(OperationsMsg.LinkKindAndKeyText(review.Kind),
            review.Kind != LinkKind.Symbolic ? null
                : OperationsMsg.LinkTargetsStoredText(review.Relative ? LinkTargetWay.Relative : LinkTargetWay.Absolute))),
            limit: _width, tone: FrameTone.Accent);
        int listTop = 5;
        if (review.Items.Length == 1)
        {
            PutField(frame, 5, OperationsMsg.LinkNameFieldText);
            listTop = 7;
        }
        int listBottom = _height - 4;
        if (review.Rows is not { } rows)
        {
            if (review.Computing) frame.Put(listTop, 0, OperationsMsg.PlanningLinksText, limit: _width, tone: FrameTone.Muted);
        }
        else
            review.PageRows = PutRootList(frame, listTop, listBottom, rows.Count, ref review.Offset, index =>
            {
                var row = rows[index];
                var shown = Fmt.Route(TerminalEvidence.Name(Path.GetFileName(row.LinkPath)), TerminalEvidence.Path(row.TargetText));
                return row.Problem is { } problem ? (TerminalText.InRow(0, "! ", TerminalText.InRow(2, shown, problem)), FrameTone.Warning)
                    : (TerminalText.InRow(0, "  ", shown), FrameTone.Default);
            });
        int problems = review.Rows?.Count(row => row.Problem is not null) ?? 0;
        var verdict = review.Problem ?? (review.Computing ? null
            : problems > 0 ? OperationsMsg.LinksCannotBeCreatedText(problems)
            : OperationsMsg.LinksWillBeCreatedText(review.Kind, review.Rows?.Count ?? 0));
        if (verdict is not null)
            PutMessage(frame, _height - 3, 2, verdict, problems > 0 || review.Problem is not null ? FrameTone.Warning : FrameTone.Muted);
        frame.Put(_height - 1, 0, FitKeys(_width,
            OperationsMsg.EnterCreateF2KindF3Relative()), tone: FrameTone.Accent);
    }
}
