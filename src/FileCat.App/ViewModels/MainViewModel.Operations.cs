using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using FileCat.App.Messages;
using FileCat.Transfers;
using FileCat.App.Services;
using FileCat.App.Views;
using FileCat.Core.Archives;
using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Localization;
using FileCat.Core.Permissions;
using FileCat.Core.Resources;
using FileCat.Core.Selection;
using FileCat.Core.State;
using FileCat.Core.Tools;
using FileCat.Core.Threading;

namespace FileCat.App.ViewModels;

internal readonly record struct TransferDestinationResolution(Location? Destination, string? NewName, LocalizedText? Error, LocalizedText Description)
{
    public bool Valid => Destination is not null && Error is null;
}

/// <summary>
/// File operations (plan §4.3–4.4, §9): every mutation goes through the job engine (AI-02). The destination
/// shown in the dialog is captured when the job is confirmed (AI-07); after an operation fully processed
/// items are unmarked and failed or skipped items stay marked for a retry (D-36).
/// </summary>
public sealed partial class MainViewModel
{
    internal Func<string, bool> TransferDestinationDirectoryExists { get; set; } = Directory.Exists;
    private readonly Dictionary<Job, (TabViewModel Tab, Location Location)> _jobOrigins = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Job, System.Runtime.CompilerServices.StrongBox<long>> _jobStartInput = new();
    private readonly Dictionary<Job, long> _localCopyMarkRevisions = new();
    private bool _showingDecision;
    private OperationCenterViewModel? _operations;

    public OperationCenterViewModel Operations => _operations ??= CreateOperations();

    private OperationCenterViewModel CreateOperations()
    {
        var oc = new OperationCenterViewModel(Services.Jobs, Services.Providers.Display);
        oc.CanReviewArchiveCleanup = job => Services.ArchiveCleanupLease is not null && ArchiveCleanupReview.CanOffer(job) ||
            Services.ArchiveCreationCleanupLease is not null && ArchiveCreationCleanupReview.CanOffer(job) ||
            Services.ArchiveExchangeRecovery is not null && ArchiveExchangeCleanupReview.CanOffer(job) ||
            Services.ArchiveDiscardLease is not null && ArchiveDiscardReview.CanOffer(job);
        Services.Jobs.DecisionRequested += d => Services.Ui.Post(() => EnqueueDecision(d));
        Services.Jobs.JobFinished += job => Services.Ui.Post(() => OnJobFinished(job));
        Services.Jobs.JobAdded += _ => Services.Ui.Post(UpdateJobActivity);
        // Raised inside Submit, after the submitting command registered the job: the window's input count at its start.
        Services.Jobs.JobAdded += job => { if (_view is IDecisionFocusActions focus) _jobStartInput.AddOrUpdate(job, new(focus.InputSerial)); };
        Services.Io.HealthChanged += (device, health) =>
        {
            if (DeviceHealthText(device, health) is { } text) Services.Ui.Post(() => Notify(text, health == DeviceHealth.NotResponding));
        };
        return oc;
    }

    /// <summary>
    /// What the window says when an I/O lane stops or starts responding, or null for the lane of the comparisons of tabs shown
    /// through a link, which is no drive: one a hung folder holds only delays the refresh it would ask for.
    /// </summary>
    internal static LocalizedText? DeviceHealthText(string device, DeviceHealth health) =>
        device == LinkComparisonLane ? null
        : health == DeviceHealth.NotResponding ? OperationsMsg.DeviceNotRespondingText(device) : OperationsMsg.DeviceRespondsAgainText(device);

    private partial async Task<bool> ExecuteOperationCommandAsync(string id)
    {
        if (Core.Search.ResultSetProvider.IsWorkingSetList(ActiveTab?.Location) && await WorkingSetListCommandAsync(id)) return true;
        switch (id)
        {
            case CommandIds.StorageAttributes: await ChangeStorageAttributesAsync(); return true;
            case CommandIds.EfsProtection: await ChangeStorageAttributesAsync(efs: true); return true;
            case CommandIds.EfsFileBackup: await BackUpSelectedEfsKeysAsync(); return true;
            case CommandIds.AddToWorkingSet: await AddToWorkingSetAsync(); return true;
            case CommandIds.WorkingSets: OpenWorkingSets(); return true;
            case CommandIds.Copy:
                if (TryGetFocusedRegistryItem(out _)) await CopyRegistryAsync();
                else await TransferAsync(JobKind.Copy);
                return true;
            case CommandIds.Move: await TransferAsync(JobKind.Move); return true;
            case CommandIds.Duplicate: await DuplicateAsync(); return true;
            case CommandIds.Rename:
                if (TryGetFocusedRegistryItem(out _)) await RenameRegistryAsync();
                else await RenameAsync();
                return true;
            case CommandIds.MakeDirectory: await MakeDirectoryAsync(); return true;
            case CommandIds.Delete: await DeleteAsync(permanent: false); return true;
            case CommandIds.DeletePermanent: await DeleteAsync(permanent: true); return true;
            case CommandIds.EditNew: await EditNewAsync(); return true;
            case CommandIds.Edit: await EditFocusedAsync(); return true;
            case CommandIds.View: ViewFocused(hex: false); return true;
            case CommandIds.ChangeJournal: await OpenChangeJournalAsync(); return true;
            case CommandIds.OpenAdministratorWindow: await OpenAdministratorWindowAsync(); return true;
            case CommandIds.ViewAlternate: ViewFocused(hex: true); return true;
            case CommandIds.Undo: await UndoLastAsync(); return true;
            case CommandIds.Operations: Operations.IsOpen = !Operations.IsOpen; return true;
            case CommandIds.CopyToClipboard: await PutFilesOnClipboardAsync(cut: false); return true;
            case CommandIds.CutToClipboard: await PutFilesOnClipboardAsync(cut: true); return true;
            case CommandIds.PasteFromClipboard: await PasteAsync(); return true;
            case CommandIds.Checksum: await ChecksumAsync(); return true;
            case CommandIds.CopyUncPaths: await CopyUncPathsAsync(); return true;
            case CommandIds.ConnectNetworkDrive: ConnectDrive(connect: true); return true;
            case CommandIds.DisconnectNetworkDrive: ConnectDrive(connect: false); return true;
            case CommandIds.SftpConnect: await ConnectSftpAsync(); return true;
            case CommandIds.SftpDisconnect: DisconnectSftp(); return true;
            case CommandIds.RemoveFromSet: RemoveFromResultSet(); return true;
        }
        return false;
    }

    public bool CanCloseImmediately(bool reviewAnalyses = true) => !Services.Jobs.HasActiveWork && UnsavedHexEditors().Count == 0 &&
        (!reviewAnalyses || !Services.HasTemporaryAnalyses);

    /// <summary>Closing presents unsaved edits and active work: finish, cancel safely, or keep the app open (plan §9.3).</summary>
    public async Task<bool> ConfirmExitWithActiveWorkAsync(bool reviewAnalyses = true)
    {
        if (reviewAnalyses && !await ConfirmExitWithAnalysesAsync()) return false;
        if (!await ConfirmCloseHexEditorsAsync()) return false;
        var active = Services.Jobs.Jobs.Where(j => !j.State.IsFinished()).ToList();
        if (active.Count == 0) return true;
        // A text block per paragraph and per operation: line breaks inside one wrapped text spin Avalonia's headless
        // layout (tests reach this when a test's job still waits for an answer).
        var content = new Avalonia.Controls.StackPanel { Spacing = 4, MaxWidth = 620 };
        content.Children.Add(new Avalonia.Controls.TextBlock
        {
            Text = OperationsMsg.ClosingStopsOperations,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Avalonia.Thickness(0, 0, 0, 6),
        });
        foreach (string line in DialogText.FirstOf(active.Select(j => OperationsMsg.OperationInStateText(j.TitleText, j.State.Describe()))))
            content.Children.Add(new Avalonia.Controls.TextBlock { Text = line, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var r = await Dialogs.ShowCustomAsync(OperationsMsg.OperationsStillRunning, content,
            [new DialogButton(OperationsMsg.KeepFileCatOpen, "keep", IsDefault: true, IsCancel: true),
             new DialogButton(OperationsMsg.ExitWhenFinished, "later"), new DialogButton(OperationsMsg.StopAndExit, "stop", IsDanger: true)]);
        if (r as string == "later")
        {
            _exitWhenIdle = true;
            Notify(OperationsMsg.FileCatClosesWhenRunningOperationsFinishText);
            return false;
        }
        if (r as string != "stop")
        {
            _exitWhenIdle = false;
            return false;
        }
        foreach (var j in active) j.Cancel();
        // On the monotonic clock: a wall-clock step would end the wait at once or stretch it by the step.
        long waitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        while (Services.Jobs.HasActiveWork && System.Diagnostics.Stopwatch.GetElapsedTime(waitStarted) < TimeSpan.FromSeconds(10))
            await Task.Delay(50);
        // A native call can outlive the bounded wait. Keep the window and its
        // journal owner alive until that call returns and the job retires.
        _exitWhenIdle = true;
        if (!Services.Jobs.HasActiveWork)
        {
            _exitWhenIdle = false;
            return true;
        }
        Notify(OperationsMsg.ClosesAfterCurrentStepText);
        return false;
    }

    // ---- Selection helpers ----------------------------------------------------------------------------

    private (TabViewModel Tab, IReadOnlyList<ItemRef> Items, int HiddenMarked, LocalizedText Summary)? SourceSelection()
    {
        var tab = ActiveTab;
        if (tab?.Location is null) return null;
        var stats = tab.Listing.GetMarkStats();
        bool quickProjection = tab.Listing.QuickNameFilter is not null;
        var items = tab.Listing.GetSelection(includeHiddenMarks: true);
        if (items.Count == 0)
        {
            Notify(NothingChosenReason(tab));
            return null;
        }
        if (quickProjection && stats.HiddenByFilter > 0)
            Notify(OperationsMsg.HiddenMarksExcludedText(stats.HiddenByFilter));
        // A captured (huge) selection is exactly the marks: summarize from the cached statistics, not by enumerating.
        var summary = quickProjection && items is SelectionSnapshot
            ? DialogContractsMsg.ItemsText(items.Count)
            : items is SelectionSnapshot
            ? DialogText.SizeSummary(stats.Files, stats.Directories, stats.Bytes, stats.SizesIncomplete)
            : SizeSummary(items);
        return (tab, items, quickProjection ? 0 : stats.HiddenByFilter, summary);
    }

    /// <summary>
    /// The question F8 asks where nothing can go to the Trash or Recycle Bin.
    /// </summary>
    internal static LocalizedText NoRecycleBinQuestion(RecycleClassification why, int count, LocalizedText summary) => DialogText.Paragraphs(
        Fmt.Sentences(RecycleText.Refusal(why), count == 1 ? OperationsMsg.ItemCannotGoToBinText(RecycleText.Kind) : OperationsMsg.ItemsCannotGoToBinText(RecycleText.Kind)),
        OperationsMsg.DeletePermanentlyQuestionText(summary));

    private static LocalizedText SizeSummary(IReadOnlyList<ItemRef> items)
    {
        long bytes = items.Where(i => !i.IsContainer && i.Size > 0).Sum(i => i.Size);
        int dirs = items.Count(i => i.IsContainer);
        return DialogText.SizeSummary(items.Count - dirs, dirs, bytes, dirs > 0);
    }

    // ---- Copy / move ---------------------------------------------------------------------------------

    private async Task TransferAsync(JobKind kind, IReadOnlyList<ItemRef>? explicitItems = null,
        Location? explicitDestination = null, TabViewModel? explicitSource = null)
    {
        if (kind == JobKind.Copy && explicitItems is null && explicitDestination is null && explicitSource is null &&
            ActiveTab is { Location.IsFileSystem: true } localSource &&
            Workspace.ActiveTarget?.ActiveTab?.Location is null or { IsFileSystem: true })
        {
            await TransferReviewedLocalAsync(localSource, Workspace.ActiveTarget, JobKind.Copy);
            return;
        }
        var sel = explicitItems is null ? SourceSelection() : null;
        if (sel is null && explicitItems is null) return;
        var tab = explicitSource ?? sel?.Tab ?? ActiveTab!;
        var items = explicitItems ?? sel!.Value.Items;
        IReadOnlyList<ItemRef>? finalItems = null, submitted = null;
        try
        {
            var source = tab.Location!;
            var sourceCaps = Services.Providers.For(source).GetCapabilities(source);
            bool analysisResults = source.Scheme == Schemes.AnalysisFolder;
            if (analysisResults && !await VerifyAnalysisPanelItemsAsync(tab, items)) return;
            bool requireResultSourceMetadata = source.Scheme == Schemes.ResultSet && items.All(i => i.FileSystemPath is not null);
            bool reviewableWindowsResults = false;
            if (requireResultSourceMetadata)
            {
                var inspected = await Task.Run(() =>
                {
                    bool ordinaryEntries = true;
                    foreach (var item in items)
                    {
                        if (!SourcePathReview.MatchesSelectionMetadata(item, Services.Jobs.FileOperations))
                            return (Current: false, OrdinaryEntries: false);
                        ordinaryEntries &= (item.Kind is EntryKind.File or EntryKind.Directory) &&
                            (item.Flags & EntryFlags.Link) == 0;
                    }
                    return (Current: true, OrdinaryEntries: ordinaryEntries);
                });
                if (!inspected.Current)
                {
                    Notify(OperationsMsg.SelectedResultChangedText, true);
                    return;
                }
                reviewableWindowsResults = inspected.OrdinaryEntries;
                if (OperatingSystem.IsWindows() && kind == JobKind.Copy && !reviewableWindowsResults)
                {
                    Notify(OperationsMsg.SelectedResultUnsupportedText, true);
                    return;
                }
            }
            if (kind == JobKind.Move && (sourceCaps & LocationCapabilities.MoveSource) == 0)
            {
                Notify(Fmt.Sentences(Services.Providers.For(source).ExplainUnavailable(source, LocationCapabilities.MoveSource),
                    OperationsMsg.UseCopyInsteadText()), true);
                return;
            }
            var target = Workspace.ActiveTarget;
            var destination = explicitDestination ?? target?.ActiveTab?.Location;
            if (explicitDestination is null && Core.Search.ResultSetProvider.IsPersistent(destination))
            {
                // Toward a working set F5 and F6 collect references (FAR's Temporary Panel); nothing is copied or moved.
                await AddToTargetWorkingSetAsync(kind, items, destination!, sel?.Summary ?? SizeSummary(items));
                return;
            }
            bool reviewedResultTransfer = OperatingSystem.IsLinux() && (kind == JobKind.Copy || kind == JobKind.Move) ||
                OperatingSystem.IsWindows() && (kind == JobKind.Copy && reviewableWindowsResults ||
                    kind == JobKind.Move && Services.Jobs.FileOperations.SupportsReviewedMoveWithParents);
            if (reviewedResultTransfer && explicitItems is null &&
                explicitDestination is null && explicitSource is null &&
                Core.Search.ResultSetProvider.IsResultSet(source) && (destination is null or { IsFileSystem: true }) &&
                items.All(item => item.FileSystemPath is not null))
            {
                await TransferReviewedLocalAsync(tab, target, kind);
                return;
            }
            if (DesktopReleaseFeatures.DestinationPanelReview && kind == JobKind.Move && source.IsFileSystem &&
                explicitItems is null && explicitDestination is null && explicitSource is null &&
                destination is null or { IsFileSystem: true } &&
                (!OperatingSystem.IsWindows() || Services.Jobs.FileOperations.SupportsReviewedMoveWithParents))
            {
                await TransferReviewedLocalAsync(tab, target, kind);
                return;
            }
            string destText = destination is { IsFileSystem: true } d ? AppendSeparator(d.Path) : destination is null ? string.Empty : Services.Providers.Display(destination);
            if (items.Count == 1 && explicitDestination is null && destination is null) destText = string.Empty;
            var summary = explicitItems is null ? sel!.Value.Summary : SizeSummary(items);
            var request = await OperationDialogs.ShowTransferAsync(this, new TransferDialogInput(
                kind, items, summary, destText, target is null ? null : OperationsMsg.PanelAsDestinationText(target.Number),
                sel?.HiddenMarked ?? 0, source.Scheme == Schemes.ResultSet, explicitDestination is null ? PanelDestinations(tab) : null)
            { InitialLocation = destination, BaseLocation = source });
            if (request is null) return;
            Location? destLocation = request.ResolvedDestination;
            string? newName = request.NewName;
            if (destLocation is null) { Notify(OperationsMsg.DestinationChangedText, true); return; }
            // Hidden marks are excluded only when there are some and the user did not include them.
            finalItems = request.IncludeHidden || explicitItems is not null || (sel?.HiddenMarked ?? 0) == 0 ? items : tab.Listing.GetSelection(includeHiddenMarks: false);
            if (analysisResults && (tab.Location != source || !await VerifyAnalysisPanelItemsAsync(tab, finalItems))) return;
            if (destLocation?.Scheme is Schemes.Zip or Schemes.Archive)
            {
                await AddToArchiveTransferAsync(kind, finalItems, destLocation, request.Options, newName,
                    request.Queue ? QueueMode.Queue : QueueMode.Start, tab, source);
                return;
            }
            if (kind == JobKind.Move && newName is null && destLocation is { } dl && ItemSources.Parents(finalItems)!.Contains(dl))
            {
                Notify(OperationsMsg.ItemsAlreadyInThatFolderText);
                return;
            }
            AppServices.RememberText(Services.History.CopyDestinations, request.Destination);
            // Result-set items carry their relative folders; the executor recreates them unless flattening.
            var job = Services.Jobs.Submit(new JobRequest
            {
                Kind = source.IsFileSystem || kind == JobKind.Move ? kind : JobKind.Copy,
                Sources = finalItems,
                Destination = destLocation,
                NewName = newName,
                Options = request.Options,
                Mode = request.Queue ? QueueMode.Queue : QueueMode.Start,
                RequireResultSourceMetadata = requireResultSourceMetadata,
            });
            submitted = finalItems;
            Track(job, tab);
            tab.Listing.RememberOperation(finalItems);
        }
        finally
        {
            ReleaseUnsubmitted(submitted, sel?.Items, finalItems);
        }
    }

    private async Task TransferReviewedLocalAsync(TabViewModel source, PanelViewModel? target, JobKind kind)
    {
        var targetTab = target?.ActiveTab;
        var targetLocation = targetTab?.Location;
        bool denseCapture = source.Listing.MarkedCount > 64;
        using var draft = await LocalCopyDraft.CaptureAsync(source.Listing, targetLocation,
            () => DesktopReleaseFeatures.DestinationPanelReview || ReferenceEquals(Workspace.ActiveTarget, target) &&
                ReferenceEquals(target?.ActiveTab, targetTab) && targetTab?.Location == targetLocation,
            Services.Ui, Services.Io, Services.Jobs.FileOperations, pinCapturedSelection: DesktopReleaseFeatures.DestinationPanelReview);
        if (draft is null)
        {
            Notify(!denseCapture ? NothingChosenReason(source)
                : kind == JobKind.Move ? OperationsMsg.SelectionChangedOpeningMoveText() : OperationsMsg.SelectionChangedOpeningCopyText());
            return;
        }
        var input = new TransferDialogInput(kind, [], LocalizedText.Empty, targetLocation is null ? "" : AppendSeparator(targetLocation.Path),
            target is null ? null : OperationsMsg.PanelAsDestinationText(target.Number), draft.HiddenRootCount,
            Core.Search.ResultSetProvider.IsResultSet(draft.SourceLocation), PanelDestinations(source))
        {
            BaseLocation = draft.SourceLocation, InitialLocation = targetLocation, LocalDraft = draft,
        };
        var accepted = await OperationDialogs.ShowTransferAsync(this, input);
        if (accepted is null) return;
        var mode = accepted.Queue ? QueueMode.Queue : QueueMode.Start;
        void Register(Job job)
        {
            _jobOrigins[job] = (source, draft.SourceLocation);
            _localCopyMarkRevisions[job] = draft.MarkRevision;
            source.Listing.RememberOperation(job.Request.Sources);
        }
        if (accepted.LocalReview is { } reviewed)
        {
            if (!draft.IsCurrent(reviewed))
            {
                Notify(OperationsMsg.ReviewExpiredText(kind == JobKind.Move ? JobKind.Move : JobKind.Copy), true);
                return;
            }
            draft.Submit(reviewed, mode, Services.Jobs, Register);
            AppServices.RememberText(Services.History.CopyDestinations, accepted.Destination);
            return;
        }
        // The user explicitly selected the provider parser. Keep those providers' existing admission paths.
        if (!draft.IsSelectionCurrent || accepted.ResolvedDestination is not { } destination) return;
        var roots = draft.RetainRoots(accepted.IncludeHidden);
        bool submitted = false;
        try
        {
            if (destination.Scheme is Schemes.Zip or Schemes.Archive)
            {
                await AddToArchiveTransferAsync(kind, roots, destination, accepted.Options, accepted.NewName,
                    mode, source, draft.SourceLocation);
                return;
            }
            Services.Jobs.SubmitWithRegistration(new JobRequest
            {
                Kind = kind, Sources = roots, Destination = destination, NewName = accepted.NewName,
                Options = accepted.Options, Mode = mode,
                RequireResultSourceMetadata = Core.Search.ResultSetProvider.IsResultSet(draft.SourceLocation),
            }, Register);
            submitted = true;
            AppServices.RememberText(Services.History.CopyDestinations, accepted.Destination);
        }
        finally
        {
            if (!submitted) roots.Release();
        }
    }

    /// <summary>The panel locations captured by a transfer or Pack review, with the eligible target first.</summary>
    private List<PanelDestination> PanelDestinations(TabViewModel source)
    {
        var list = new List<PanelDestination>();
        var target = Workspace.ActiveTarget;
        foreach (var panel in Workspace.Panels)
        {
            if (panel.ActiveTab?.Location is not { } location) continue;
            if (!DesktopReleaseFeatures.DestinationPanelReview)
            {
                if (!ReferenceEquals(panel, source.Panel) && location.IsFileSystem)
                    list.Add(new PanelDestination(panel.Number, panel.ActiveTab.Title, AppendSeparator(location.Path)));
                continue;
            }
            var role = ReferenceEquals(panel, source.Panel) ? OperationsMsg.SourcePanelText(panel.Number) :
                ReferenceEquals(panel, target) ? OperationsMsg.TargetPanelText(panel.Number) : OperationsMsg.OtherPanelText(panel.Number);
            var choice = location.IsFileSystem ? new PanelDestination(panel.Number, panel.ActiveTab.Title, AppendSeparator(location.Path), role) :
                new PanelDestination(panel.Number, panel.ActiveTab.Title, Services.Providers.Display(location), role, OperationsMsg.NeedsProviderDestinationText);
            if (ReferenceEquals(panel, target)) list.Insert(0, choice);
            else list.Add(choice);
        }
        return list;
    }

    /// <summary>Why a command that acts on items has none: the cursor on "..", or an empty folder.</summary>
    internal static LocalizedText NothingChosenReason(TabViewModel? tab) =>
        tab is not null && tab.Listing.TryGetFocused(out var focused) && focused.Kind == EntryKind.Parent
            ? OperationsMsg.CursorOnParentText : OperationsMsg.NothingFocusedOrMarkedText;

    /// <summary>Releases captured selections that did not become a job's sources (the job's are released when it finishes).</summary>
    private static void ReleaseUnsubmitted(IReadOnlyList<ItemRef>? submitted, params IReadOnlyList<ItemRef>?[] captured)
    {
        foreach (var c in captured)
        {
            if (c is not null && !ReferenceEquals(c, submitted)) ItemSources.Release(c);
        }
    }

    private static string AppendSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    /// <summary>The transfer form and its submission use this same captured interpretation. Filesystem probes stay on a device worker.</summary>
    internal async Task<TransferDestinationResolution> ResolveTransferDestinationAsync(string text, IReadOnlyList<ItemRef> items,
        Location? context, Location? unchangedLocation = null, string? unchangedText = null, CancellationToken cancellationToken = default)
    {
        string t = text.Trim();
        if (t.Length == 0) return Refused(OperationsMsg.EnterDestinationText);
        if (unchangedLocation is { IsFileSystem: false } original && t == unchangedText)
        {
            var originalProvider = Services.Providers.For(original);
            if ((originalProvider.GetCapabilities(original) & LocationCapabilities.TransferTarget) == 0)
                return Refused(originalProvider.ExplainUnavailable(original, LocationCapabilities.TransferTarget));
            return new(original, null, null, original.Scheme == Schemes.Archive
                ? OperationsMsg.ToPlaceInArchiveText(Place(original)) : OperationsMsg.ToPlaceText(Place(original)));
        }
        Location? loc;
        try
        {
            bool parsed;
            if (unchangedLocation?.Scheme == Schemes.Archive)
            {
                // Archive path recognition probes the filesystem. Keep it on the container's device worker.
                var result = await Services.Io.Run(Services.Archives.GetDeviceKey(unchangedLocation), IoPriority.Interactive, ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    bool found = Services.Providers.TryParse(t, context, out var value);
                    return (Found: found, Value: value);
                }, cancellationToken);
                parsed = result.Found; loc = result.Value;
            }
            else parsed = Services.Providers.TryParse(t, context, out loc);
            if (!parsed || loc is null)
                return Refused(OperationsMsg.NotRecognizedDestinationText);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Refused(OperationsMsg.DestinationCannotBeParsedText(ErrorText.ForPeople(ex)));
        }
        if (!loc.IsFileSystem)
        {
            if (loc.Scheme == Schemes.Archive)
                return ResolveNativeArchiveDestination(loc, items.Count, t.EndsWith('\\') || t.EndsWith('/'));
            var provider = Services.Providers.For(loc);
            if ((provider.GetCapabilities(loc) & LocationCapabilities.TransferTarget) == 0)
                return Refused(provider.ExplainUnavailable(loc, LocationCapabilities.TransferTarget));
            return new(loc, null, null, OperationsMsg.ToPlaceText(Place(loc)));
        }
        string path = loc.Path;
        string root = Path.GetPathRoot(path) ?? string.Empty;
        foreach (var component in path[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            if (PathUtil.ValidateNewName(component) is { } bad)
                return Refused(OperationsMsg.DestinationPartInvalidText(component, bad));
        bool endsWithSep = t.EndsWith('\\') || t.EndsWith('/');
        return await Services.Io.Run(PathUtil.GetDeviceKey(path), IoPriority.Interactive, ct =>
        {
            ct.ThrowIfCancellationRequested();
            if (unchangedLocation?.Scheme == Schemes.Archive && Services.Archives.TryParse(path, null, out var nativeLocation) && nativeLocation is not null)
                return ResolveNativeArchiveDestination(nativeLocation, items.Count, endsWithSep);
            // The filesystem provider also accepts paths below a ZIP file. Rebind those paths on the device worker
            // before treating a non-existent child as a filesystem folder. The accepted mapping stays in the draft.
            if (unchangedLocation?.Scheme == Schemes.Zip && Services.Zip.TryParse(path, null, out var archiveLocation) && archiveLocation is not null)
            {
                ct.ThrowIfCancellationRequested();
                if ((Services.Zip.GetCapabilities(archiveLocation) & LocationCapabilities.TransferTarget) == 0)
                    return Refused(Services.Zip.ExplainUnavailable(archiveLocation, LocationCapabilities.TransferTarget));
                if (archiveLocation.Path.Length > 0 && Core.Archives.ArchivePaths.Problem(archiveLocation.Path) is { } problem)
                    return Refused(problem);
                if (Services.Zip.DirectoryExists(archiveLocation))
                    return new TransferDestinationResolution(archiveLocation, null, null, OperationsMsg.IntoArchiveFolderText(Place(archiveLocation)));
                var parent = Services.Zip.GetParent(archiveLocation);
                if (parent?.Scheme == Schemes.Zip && Services.Zip.DirectoryExists(parent))
                {
                    string name = Services.Zip.GetNameInParent(archiveLocation)!;
                    if (!endsWithSep && items.Count == 1)
                        return new TransferDestinationResolution(parent, name, null, OperationsMsg.AsNameInText(name, Place(parent)));
                    if (Services.Zip.CopiesOf(parent, name) > 0)
                        return Refused(OperationsMsg.ArchiveFileUsesFolderNameText);
                }
                return new TransferDestinationResolution(archiveLocation, null, null, OperationsMsg.ArchiveFolderWillBeCreatedText(Place(archiveLocation)));
            }
            if (TransferDestinationDirectoryExists(path))
                return new TransferDestinationResolution(loc, null, null, OperationsMsg.IntoFolderText(PathValue.Local(path)));
            if (!endsWithSep && items.Count == 1)
            {
                string? parent = Path.GetDirectoryName(path);
                ct.ThrowIfCancellationRequested();
                if (parent is not null && TransferDestinationDirectoryExists(parent))
                {
                    string name = Path.GetFileName(path);
                    if (PathUtil.ValidateNewName(name) is { } bad)
                        return Refused(bad);
                    return new TransferDestinationResolution(Location.FileSystem(parent), name, null, OperationsMsg.AsNameInText(name, PathValue.Local(parent)));
                }
            }
            return new TransferDestinationResolution(loc, null, null, OperationsMsg.FolderWillBeCreatedText(PathValue.Local(path)));
        }, cancellationToken);
    }

    private static TransferDestinationResolution Refused(LocalizedText problem) => new(null, null, problem, LocalizedText.Empty);

    private PathValue Place(Location location) => PathValue.Shown(Services.Providers.Display(location));

    // This is a provisional interpretation from the listing cache. Submission resolves it against a fresh strict catalog.
    private TransferDestinationResolution ResolveNativeArchiveDestination(Location location, int count, bool trailingSeparator)
    {
        if ((Services.Archives.GetCapabilities(location) & LocationCapabilities.TransferTarget) == 0)
            return Refused(Services.Archives.ExplainUnavailable(location, LocationCapabilities.TransferTarget));
        if (location.Path.Length > 0 && Core.Archives.ArchivePaths.Problem(location.Path) is { } problem)
            return Refused(problem);
        if (Services.Archives.CachedDirectoryHint(location) == true || trailingSeparator || count != 1)
            return new(location, null, null, OperationsMsg.IntoArchiveFolderRebuiltText(Place(location)));
        var parent = Services.Archives.GetParent(location);
        if (parent?.Scheme != Schemes.Archive) return new(location, null, null, OperationsMsg.ToPlaceInArchiveText(Place(location)));
        string name = Services.Archives.GetNameInParent(location)!;
        return new(parent, name, null, OperationsMsg.AsNameInArchiveText(name, Place(parent)));
    }

    private void Track(Job job, TabViewModel tab)
    {
        if (tab.Location is { } l) _jobOrigins[job] = (tab, l);
    }

    private async Task DuplicateAsync()
    {
        var tab = ActiveTab;
        if (tab?.Location is not { IsFileSystem: true } loc || !tab.Listing.TryGetFocused(out var f) || f.Kind == EntryKind.Parent) return;
        var suggestion = PathUtil.MakeUniqueName(f.Name, n => File.Exists(Path.Combine(loc.Path, n)) || Directory.Exists(Path.Combine(loc.Path, n)), f.IsContainer);
        var r = await Dialogs.PromptAsync(new PromptOptions(OperationsMsg.DuplicateHere, OperationsMsg.CopyHereAs(f.Name))
        {
            Text = suggestion,
            SelectStem = !f.IsContainer,
            Validate = n => ValidateSiblingName(loc.Path, n, f.Name),
            ConfirmText = OperationsMsg.Duplicate,
        });
        if (r is null) return;
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        var job = Services.Jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [item], Destination = loc, NewName = r.Text });
        Track(job, tab);
        _focusAfter[job] = r.Text;
    }

    private readonly Dictionary<Job, string> _focusAfter = new();

    private static string? ValidateSiblingName(string dir, string name, string? current = null)
    {
        if (ValidateRenameName(name, current) is { } problem) return problem;
        bool caseOnly = current is not null && string.Equals(name, current, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (File.Exists(Path.Combine(dir, name)) || Directory.Exists(Path.Combine(dir, name)))) return OperationsMsg.NameExistsHere;
        return null;
    }

    private static string? ValidateRenameName(string name, string? current) =>
        PathUtil.ValidateNewName(name) ?? (string.Equals(name, current, StringComparison.Ordinal) ? OperationsMsg.NameUnchanged : null);

    /// <summary>File-system names being edited in their rows now: the rename a Shell New command offers never takes over one.</summary>
    private int _inlineRenames;

    private async Task RenameAsync()
    {
        var tab = ActiveTab;
        if (tab?.Location is not { } loc || !tab.Listing.TryGetFocused(out var f) || f.Kind == EntryKind.Parent) return;
        if (loc.Scheme == Schemes.Archive || ZipWorker(loc))
        {
            await RenameNativeArchiveMemberAsync(tab, loc);
            return;
        }
        if (loc.Scheme == Schemes.Zip)
        {
            await RenameArchiveMemberAsync(tab, loc);
            return;
        }
        if (loc.Scheme is Schemes.Sftp or Schemes.Mtp)
        {
            await RenameRemoteAsync(tab, f);
            return;
        }
        var caps = Services.Providers.For(loc).GetCapabilities(loc);
        if ((caps & LocationCapabilities.Rename) == 0 || !loc.IsFileSystem && loc.Scheme != Schemes.ResultSet)
        {
            Notify(Services.Providers.For(loc).ExplainUnavailable(loc, LocationCapabilities.Rename), true);
            return;
        }
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        string? newName;
        _inlineRenames++;
        try
        {
            newName = await View.RenameInlineAsync(new PromptOptions(OperationsMsg.RenameTitle, OperationsMsg.NewNameFor(f.Name))
            {
                Text = f.Name,
                SelectStem = !f.IsContainer,
                Validate = n => ValidateRenameName(n, f.Name),
                ConfirmText = DialogContractsMsg.Rename,
            });
        }
        finally { _inlineRenames--; }
        if (newName is null) return;
        var job = Services.Jobs.Submit(new JobRequest { Kind = JobKind.Rename, Sources = [item], NewName = newName });
        Track(job, tab);
        _focusAfter[job] = newName;
    }

    private async Task MakeDirectoryAsync(TabViewModel? contextTab = null)
    {
        var tab = contextTab ?? ActiveTab;
        if (tab?.Location?.Scheme == Schemes.Registry) { await CreateRegistryAsync(); return; }
        if (tab?.Location is { } nativeArchiveFolder && (nativeArchiveFolder.Scheme == Schemes.Archive || ZipWorker(nativeArchiveFolder)))
        {
            await CreateNativeArchiveFolderAsync(tab, nativeArchiveFolder);
            return;
        }
        if (tab?.Location is { Scheme: Schemes.Zip } archiveFolder)
        {
            await CreateArchiveFolderAsync(tab, archiveFolder);
            return;
        }
        if (tab?.Location is { Scheme: Schemes.Sftp or Schemes.Mtp } remoteFolder && (Services.Providers.For(remoteFolder).GetCapabilities(remoteFolder) & LocationCapabilities.CreateDirectory) != 0)
        {
            await CreateRemoteFolderAsync(tab, remoteFolder);
            return;
        }
        if (tab?.Location is not { IsFileSystem: true } loc) return;
        // The platform's separators nest folders: / everywhere, and \ on Windows. Elsewhere \ is an ordinary name
        // character, which is how the folder is created and what Rename allows.
        char[] separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];
        var r = await Dialogs.PromptAsync(new PromptOptions(OperationsMsg.CreateFolderTitle, OperationsMsg.FolderNamePrompt(Path.DirectorySeparatorChar.ToString()))
        {
            Validate = n =>
            {
                var parts = n.Split(separators, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) return OperationsMsg.NameCannotBeEmpty;
                foreach (var p in parts) if (PathUtil.ValidateNewName(p) is { } bad) return bad;
                return Directory.Exists(Path.Combine(loc.Path, n)) || File.Exists(Path.Combine(loc.Path, n)) ? OperationsMsg.NameExistsHere : null;
            },
            ConfirmText = DialogContractsMsg.Create,
        });
        if (r is null) return;
        var job = Services.Jobs.Submit(new JobRequest { Kind = JobKind.CreateDirectory, Destination = loc, NewName = r.Text.Trim(separators) });
        Track(job, tab);
        _focusAfter[job] = r.Text.Split(separators, StringSplitOptions.RemoveEmptyEntries)[0];
    }

    private async Task EditNewAsync()
    {
        var tab = ActiveTab;
        if (tab?.Location is not { IsFileSystem: true } loc) return;
        var r = await Dialogs.PromptAsync(new PromptOptions(OperationsMsg.EditNewFileTitle, OperationsMsg.NewFileName)
        {
            Validate = n => PathUtil.ValidateNewName(n) ?? (Directory.Exists(Path.Combine(loc.Path, n)) ? OperationsMsg.FolderWithThisNameExists : null),
            ConfirmText = OperationsMsg.CreateAndEdit,
        });
        if (r is null) return;
        var full = Path.Combine(loc.Path, r.Text);
        if (File.Exists(full))
        {
            LaunchEditor(full);
            return;
        }
        var job = Services.Jobs.Submit(new JobRequest { Kind = JobKind.CreateFile, Destination = loc, NewName = r.Text });
        Track(job, tab);
        _focusAfter[job] = r.Text;
        _editAfter[job] = full;
    }

    private readonly Dictionary<Job, string> _editAfter = new();

    // ---- Delete -------------------------------------------------------------------------------------

    private async Task DeleteAsync(bool permanent)
    {
        if (TryGetFocusedRegistryItem(out _)) { await DeleteRegistryAsync(); return; }
        var sel = SourceSelection();
        if (sel is null) return;
        var (tab, items, hidden, summary) = sel.Value;
        IReadOnlyList<ItemRef>? finalItems = null, submitted = null;
        try
        {
            var loc = tab.Location!;
            if (loc.Scheme == Schemes.HiddenData)
            {
                await DeleteHiddenDataAsync(tab, items);
                return;
            }
            if (loc.Scheme == Schemes.Archive || ZipWorker(loc))
            {
                await DeleteNativeArchiveMembersAsync(loc, items.ToList());
                return;
            }
            if (loc.Scheme == Schemes.Zip)
            {
                if (items.Count > MaxArchiveBatch) { Notify(OperationsMsg.DeleteLimitText(MaxArchiveBatch), true); return; }
                await DeleteArchiveMembersAsync(loc, items.ToList());
                return;
            }
            if (loc.Scheme is Schemes.Sftp or Schemes.Mtp)
            {
                await DeleteRemoteAsync(tab, items, summary);
                return;
            }
            var provider = Services.Providers.For(loc);
            var caps = provider.GetCapabilities(loc);
            if (loc.Scheme != Schemes.ResultSet && (caps & LocationCapabilities.Delete) == 0)
            {
                Notify(provider.ExplainUnavailable(loc, LocationCapabilities.Delete), true);
                return;
            }
            if (ItemSources.Parents(items)!.Any(p => !p.IsFileSystem))
            {
                Notify(OperationsMsg.DeletingFileSystemItemsOnlyText, true);
                return;
            }
            // Pre-classify items the Recycle Bin cannot take and ask before starting (plan §9.2). Only a bounded
            // set of examples is kept; the count is exact.
            var fs = Services.Platform.FileOperations;
            var examples = new List<(string Name, RecycleClassification Why)>();
            int unrecyclable = 0;
            bool confirmedPermanent = false;
            if (!permanent)
            {
                if (items.Count > 10_000) Notify(OperationsMsg.CheckingItemsForBinText(RecycleText.Kind, items.Count));
                unrecyclable = await Task.Run(() =>
                {
                    int count = 0;
                    foreach (var i in items)
                    {
                        var why = fs.ClassifyRecycle(i.FileSystemPath!, i.IsContainer ? -1 : i.Size);
                        if (why is RecycleClassification.Recyclable or RecycleClassification.Unknown) continue;
                        count++;
                        if (examples.Count < 100) examples.Add((i.Name, why));
                    }
                    return count;
                });
                if (unrecyclable == items.Count)
                {
                    // No bin at all here: offer an explicit permanent deletion instead of a silent fallback.
                    var ok = await Dialogs.ConfirmAsync(OperationsMsg.DeletePermanentlyTitle,
                        Fmt.Lines(NoRecycleBinQuestion(examples[0].Why, items.Count, summary), DialogText.Names(items.Take(8).Select(i => i.Name), total: items.Count)),
                        DialogContractsMsg.DeletePermanently, danger: true);
                    if (!ok) return;
                    permanent = true;
                    confirmedPermanent = true;
                }
            }
            var input = new DeleteDialogInput(items, summary, permanent, hidden, examples.Select(u => (u.Name, RecycleText.Refusal(u.Why))).ToList(),
                loc.Scheme == Schemes.ResultSet, permanent ? 0 : unrecyclable);
            if (permanent) input = input with { Unrecyclable = [] };
            // Already confirmed as a permanent deletion, or no confirmation wanted: ask again only about hidden marks.
            if (hidden == 0 && (confirmedPermanent || !permanent && !Services.Settings.ConfirmRecycle && unrecyclable == 0))
                input = input with { SkipDialog = true };
            var choice = input.SkipDialog ? new DeleteDialogResult(false, false) : await OperationDialogs.ShowDeleteAsync(this, input);
            if (choice is null) return;
            finalItems = choice.IncludeHidden || hidden == 0 ? items : tab.Listing.GetSelection(includeHiddenMarks: false);
            var job = Services.Jobs.Submit(new JobRequest
            {
                Kind = permanent ? JobKind.Delete : JobKind.Recycle,
                Sources = finalItems,
                Options = new TransferOptions { PermanentlyDeleteUnrecyclable = choice.DeleteUnrecyclablePermanently },
            });
            submitted = finalItems;
            Track(job, tab);
            tab.Listing.RememberOperation(finalItems);
        }
        finally
        {
            ReleaseUnsubmitted(submitted, items, finalItems);
        }
    }

    private void RemoveFromResultSet()
    {
        var tab = ActiveTab;
        if (tab?.Location is not { Scheme: Schemes.ResultSet } || Services.Providers.For(tab.Location) is not Core.Search.ResultSetProvider rs) return;
        var sel = tab.Listing.GetSelection();
        var set = rs.Get(tab.Location);
        int n = rs.Remove(tab.Location, sel);
        tab.Refresh();
        if (set is { IsWorkingSet: true }) RefreshWorkingSetViews();
        Notify(set is { IsWorkingSet: true } w
            ? Fmt.Sentences(OperationsMsg.RemovedFromWorkingSetText(n, w.Title), WorkingSetsReadOnlyNote) : OperationsMsg.RemovedFromResultSetText(n));
    }

    // ---- Job completion ---------------------------------------------------------------------------------

    private void OnJobFinished(Job job)
    {
        OnEditCommitFinished(job);
        OnExternalClipboardCopyFinished(job);
        OnJobFinishedCore(job);
        OnClipboardMoveFinished(job);
        OnVirtualClipboardCopyFinished(job);
        OfferDeferredAdministratorFileRetry(job);
    }

    private void OnJobFinishedCore(Job job)
    {
        Operations.UpdateSummary();
        if (job.Kind == JobKind.StorageTransform && _storageOrigins.Remove(job, out var storageOrigin)) storageOrigin.UnmarkCompleted(job);
        if (job.Kind == JobKind.Permissions && _permissionOrigins.Remove(job, out var permissionOrigin))
            _ = UnmarkVerifiedPermissionsAsync(permissionOrigin, job);
        bool reviewedCopy = _localCopyMarkRevisions.Remove(job, out long markRevision);
        if (_jobOrigins.Remove(job, out var origin))
        {
            var tab = origin.Tab;
            if (origin.Location.Scheme == Schemes.ResultSet) FollowSetChanges(job, origin.Location);
            if (tab.Location == origin.Location && (!reviewedCopy || markRevision == tab.Listing.MarkRevision) &&
                job.Request.Sources.Count > 0 && job.Kind is not (JobKind.CreateDirectory or JobKind.CreateFile or JobKind.StorageTransform))
            {
                // Unmark what the job finished; failed and skipped roots stay marked for a retry.
                try { tab.Listing.MarkItems(job.Request.Sources, job.CompletedRootIndices, false); }
                catch (ObjectDisposedException) { }
            }
            // The tab may have been closed while the job ran: its listing is gone, and so is anything to focus.
            try
            {
                if (_focusAfter.Remove(job, out var focus) && job.State is JobState.Completed or JobState.CompletedWithIssues && tab.Location == origin.Location)
                {
                    tab.Listing.Refresh();
                    if (focus is not null) FocusWhenPresent(tab, focus);
                }
            }
            catch (ObjectDisposedException) { }
        }
        // Permissions change without a new modification time: shown values are read again.
        if (job.Kind is JobKind.Attributes or JobKind.Permissions) Services.Metadata.Invalidate();
        else if (job.Kind is not (JobKind.VerifyChecksums or JobKind.VerifyBeside or JobKind.ArchiveTest))
            foreach (var field in Services.Metadata.Fields.Where(f => f.ObservationLane)) Services.Metadata.ForgetField(field.Id);
        // Verifying only reads: nothing to list again (the rows of the files it read ask for their new results).
        if (job.Kind == JobKind.Undo) RefreshAll();
        else if (job.Kind is not (JobKind.VerifyChecksums or JobKind.VerifyBeside)) RefreshAffected(job);
        // The job captured its sources; nothing reads them after this point.
        ItemSources.Release(job.Request.Sources);
        if (_editAfter.Remove(job, out var edit) && File.Exists(edit)) LaunchEditor(edit);
        if (job.Kind == JobKind.StorageTransform)
        {
            InvalidateStorageAccounting();
            var storage = job.StorageResult;
            Notify(Fmt.Sentences(
                    Fmt.LabelValue(job.TitleText, storage is null ? OperationsMsg.StorageResultUnavailableText : StorageOperationText.Details(storage, job: job)),
                    storage?.ReviewPending == true || storage?.PersistenceFault == true ? OperationsMsg.ReviewStorageChangesInOperationsText() : null),
                StorageOperationText.Severity(storage, job.State) == "error");
        }
        else if (job.Kind == JobKind.Undo)
            Notify(OperationsMsg.UndoFinishedText(job.TitleText, job.SummaryText), job.ItemsFailed > 0);
        else if (job.PermissionReviewScope == PermissionScope.NativePropagation)
            Notify(Fmt.Parts(job.TitleText, job.State.Describe(), PermissionOperationReport.DescribePropagation(job.PermissionResults.FirstOrDefault())),
                job.State == JobState.Failed || job.ItemsFailed > 0);
        else if (job.Kind is JobKind.VerifyChecksums or JobKind.VerifyBeside) _ = OnVerifyFinishedAsync(job);
        else switch (job.State)
        {
            case JobState.Completed:
                if (job.Kind == JobKind.ArchiveTest) Notify(OperationsMsg.ArchiveTestFinishedText(job.TitleText, job.SummaryText));
                else if (job.Request.Archive is not null) Notify(Fmt.LabelValue(job.TitleText, job.SummaryText));
                else if (job.Kind is JobKind.Copy or JobKind.Move or JobKind.Recycle or JobKind.Delete or JobKind.Extract)
                    Notify(job.BytesDone > 0 && job.Kind is not (JobKind.Recycle or JobKind.Delete)
                        ? OperationsMsg.OperationDoneWithSizeText(job.TitleText, job.BytesDone) : OperationsMsg.OperationDoneText(job.TitleText));
                break;
            case JobState.CompletedWithIssues:
            case JobState.Failed:
                Notify(OperationsMsg.OperationNotCleanText(job.State, job.TitleText, JobIssue.Summarize(job.Issues) ?? job.SummaryText),
                    job.State == JobState.Failed || job.ItemsFailed > 0);
                break;
            case JobState.Canceled:
                // The summary comes last: a list of counts has no period, an archive's whole sentences have theirs.
                Notify(job.Request.Archive is not null && job.Issues.Any(issue => issue.Outcome == StepOutcome.Committed)
                    ? OperationsMsg.CanceledAfterArchiveSavedText(job.TitleText, job.SummaryText) : OperationsMsg.OperationCanceledText(job.TitleText, job.SummaryText));
                break;
        }
        UpdateJobActivity();
        if (_exitWhenIdle && !Services.Jobs.HasActiveWork)
        {
            // A new unsaved edit may have appeared while the operation ran.
            // A canceled close review must also retire this one-shot exit intent.
            _exitWhenIdle = false;
            View.CloseWhenIdle();
        }
    }

    private void FocusWhenPresent(TabViewModel tab, string name)
    {
        if (tab.Listing.FocusName(name)) return;
        void Handler(object? s, ListingChange c)
        {
            if (tab.Listing.FocusName(name) || tab.Listing.State != ListingState.Loading && !tab.Listing.IsRefreshing) tab.Listing.Changed -= Handler;
        }
        tab.Listing.Changed += Handler;
    }

    /// <summary>Refreshes every tab that shows a folder on disk (after changes made outside a job, such as recovery).</summary>
    public void RefreshAll()
    {
        foreach (var p in Workspace.Panels)
        {
            foreach (var t in p.Tabs)
            {
                if (t.Location is { IsFileSystem: true }) t.Refresh();
            }
        }
    }

    /// <summary>Refreshes tabs showing a source or destination folder of the job (watchers also do this).</summary>
    /// <summary>After a job: refreshes the tabs whose folders or archive it changed. Internal for tests.</summary>
    internal void RefreshAffected(Job job)
    {
        var folders = new HashSet<Location>();
        // Watchers usually refresh these already; a job spread over very many folders refreshes every folder tab.
        IReadOnlyCollection<Location>? parents;
        try { parents = ItemSources.Parents(job.Request.Sources, 256); }
        catch (ObjectDisposedException) { parents = null; } // released after the job finished (undo later)
        if (parents is not null) folders.UnionWith(parents);
        if (job.Request.Destination is { } d) folders.Add(d);
        // A rebuilt archive changes every folder shown inside it and the folder it is in.
        string? archive = job.Request.Archive?.ArchivePath is { } a ? Path.GetFullPath(a) : null;
        string? archiveParent = archive is null ? null : Path.GetDirectoryName(archive);
        if (archiveParent is not null) folders.Add(Location.FileSystem(archiveParent));
        HashSet<Location>? throughLinks = null;
        foreach (var p in Workspace.Panels)
        {
            foreach (var t in p.Tabs)
            {
                if (t.Location is not { } l) continue;
                if (folders.Contains(l) || l.Scheme == Schemes.ResultSet || StorageIncludesFolder(job, l) || parents is null && l.IsFileSystem ||
                    archiveParent is not null && l.IsFileSystem && string.Equals(Path.GetFullPath(l.Path), archiveParent, StringComparison.Ordinal) ||
                    archive is not null && ArchiveContainer(l) is { } container && string.Equals(Path.GetFullPath(container), archive, StringComparison.Ordinal))
                {
                    t.Refresh();
                    DirectRefreshAsked?.Invoke(t);
                }
                // The job holds the archive's path with its folder resolved (JobManager on Unix), while a tab may show it, or
                // its folder, through a link (macOS reaches its temporary folder through /var): such a place is compared
                // resolved, once for all the tabs that show it.
                else if (archive is not null && !OperatingSystem.IsWindows() && MayShowThroughLink(l, archive))
                    (throughLinks ??= []).Add(l);
            }
        }
        if (throughLinks is not null) foreach (var place in throughLinks) CompareThroughLinks(place, archive!);
    }

    /// <summary>
    /// The file-system path of the archive a ZIP or archive tab shows, or of the outermost archive that holds the archive it
    /// shows (a ZIP inside a ZIP), or null: a job that rebuilds that file changes what such a tab shows as well.
    /// </summary>
    private static string? ArchiveContainer(Location location) =>
        location.Scheme is Schemes.Zip or Schemes.Archive && location.Container is not null && location.Root is { IsFileSystem: true } root
            ? root.Path : null;

    /// <summary>
    /// Whether <paramref name="location"/> may show <paramref name="archive"/> or its folder through a link: any folder may,
    /// through a link anywhere in its path; an archive only under the archive's own name, since the comparison resolves the
    /// folders of both paths and keeps their names.
    /// </summary>
    private static bool MayShowThroughLink(Location location, string archive) =>
        location.IsFileSystem || ArchiveContainer(location) is { } container &&
            string.Equals(Path.GetFileName(container), Path.GetFileName(archive), StringComparison.Ordinal);

    /// <summary>
    /// The I/O lane of the comparisons of places shown through a link. Resolving a path reads the file system, which a hung
    /// network folder can hold for as long as it hangs, so it never runs on the UI thread; and it has a lane of its own, since
    /// on Linux and macOS every local folder, network mounts included, belongs to the one device "/": a comparison that a
    /// hung folder holds keeps none of the workers that list, read and copy local files, and no drive is reported as not
    /// responding for it (<see cref="DeviceHealthText"/>).
    /// </summary>
    internal const string LinkComparisonLane = "link comparisons"; // l10n: technical (the name of an I/O lane)

    /// <summary>
    /// A place being compared through links: the archives its queued or running comparison compares, and those that jobs
    /// finished meanwhile, which it compares next.
    /// </summary>
    private sealed class LinkComparison(string[] comparing)
    {
        public string[] Comparing = comparing;
        public readonly HashSet<string> Waiting = new(StringComparer.Ordinal);
    }

    // The places being compared through links (UI thread only). A place has one comparison at a time, so a hung folder holds
    // one worker of the lane however many jobs finish while it hangs.
    private readonly Dictionary<Location, LinkComparison> _linkComparisons = [];
    private TaskCompletionSource? _linkComparisonsDone;

    /// <summary>
    /// Completes when no place is being compared through links and every tab that showed a compared archive or its folder has
    /// been asked to refresh. For tests: a hung folder holds it for as long as it hangs.
    /// </summary>
    internal Task LinkedRefreshes => _linkComparisonsDone?.Task ?? Task.CompletedTask;

    /// <summary>For tests: a comparison of the place at the given path starts, on a worker of <see cref="LinkComparisonLane"/>.</summary>
    internal event Action<string>? LinkComparisonStarted;

    /// <summary>For tests: a comparison found that a tab shows a compared archive or its folder, and asked it to refresh.</summary>
    internal event Action<TabViewModel>? LinkRefreshAsked;

    /// <summary>For tests: <see cref="RefreshAffected"/> asked a tab that shows a changed place as spelled to refresh.</summary>
    internal event Action<TabViewModel>? DirectRefreshAsked;

    /// <summary>
    /// Resolves a path for a comparison of places shown through links, on a worker of <see cref="LinkComparisonLane"/>: a
    /// folder (true) to itself, an archive to its folder resolved with its own name. Tests record where each resolution runs
    /// and hold the ones they choose.
    /// </summary>
    internal Func<string, bool, string> LinkResolver { get; set; } = (path, folder) =>
        folder ? ArchiveLocalPath.ResolveDirectory(path) : ArchiveLocalPath.ResolveParent(path);

    /// <summary>
    /// Refreshes the tabs that show <paramref name="place"/> once it is found to show <paramref name="archive"/>, or its
    /// folder, through a link. While a comparison of the place is queued or running, a new archive waits for it and is
    /// compared after it only if it found nothing to refresh; an archive it already compares needs nothing more. A refresh
    /// it asks for comes after every job that finished meanwhile.
    /// </summary>
    private void CompareThroughLinks(Location place, string archive)
    {
        if (_linkComparisons.TryGetValue(place, out var running))
        {
            if (!running.Comparing.Contains(archive, StringComparer.Ordinal)) running.Waiting.Add(archive);
            return;
        }
        _linkComparisonsDone ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        var comparison = new LinkComparison([archive]);
        _linkComparisons.Add(place, comparison);
        StartLinkComparison(place, comparison);
    }

    private void StartLinkComparison(Location place, LinkComparison comparison)
    {
        bool folder = place.IsFileSystem;
        string path = folder ? place.Path : ArchiveContainer(place)!;
        string[] archives = comparison.Comparing;
        var resolve = LinkResolver;
        Services.Io.Run(LinkComparisonLane, IoPriority.Background, _ =>
        {
            LinkComparisonStarted?.Invoke(path);
            string shown = resolve(path, folder);
            foreach (string archive in archives)
            {
                string target = resolve(archive, false);
                if (string.Equals(shown, folder ? Path.GetDirectoryName(target) : target, StringComparison.Ordinal)) return true;
            }
            return false;
        }).ContinueWith(compared =>
        {
            // Shutdown cancels queued work; a place that cannot be resolved leaves its tabs to their watchers.
            bool shows = compared.Status == TaskStatus.RanToCompletion && compared.Result;
            _ = compared.Exception;
            Services.Ui.Post(() => FinishLinkComparison(place, comparison, shows));
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private void FinishLinkComparison(Location place, LinkComparison comparison, bool shows)
    {
        try
        {
            if (shows)
            {
                // The tabs that show the place now: one closed or navigated elsewhere meanwhile is not among them.
                foreach (var p in Workspace.Panels)
                    foreach (var t in p.Tabs.ToArray())
                        if (t.Location == place) { t.Refresh(); LinkRefreshAsked?.Invoke(t); }
                // That refresh comes after the jobs whose archives waited, so it shows what they changed here as well.
                comparison.Waiting.Clear();
            }
        }
        finally
        {
            // The place is compared again for the archives that waited only while a tab still shows it: on a hung mount
            // another comparison would only enter it again. Whatever a refresh threw, the place is not left behind.
            if (comparison.Waiting.Count > 0 && Workspace.Panels.Any(p => p.Tabs.Any(t => t.Location == place)))
            {
                comparison.Comparing = [.. comparison.Waiting];
                comparison.Waiting.Clear();
                StartLinkComparison(place, comparison);
            }
            else
            {
                _linkComparisons.Remove(place);
                if (_linkComparisons.Count == 0 && _linkComparisonsDone is { } done) { _linkComparisonsDone = null; done.TrySetResult(); }
            }
        }
    }

    private bool _exitWhenIdle;

    /// <summary>
    /// Continues an interrupted copy or move with a new job (plan §9.3: reality is inspected, nothing is replayed
    /// blindly). Partial files of the interruption are removed first, sources that no longer exist (already moved)
    /// are left out, and items that already arrived are skipped. False when nothing was started.
    /// </summary>
    public Task<bool> RunInterruptedAgainAsync(InterruptedJob job) => RunInterruptedOwnedAsync(job);

    /// <summary>At exit or sign-out: running jobs stop at their next safe boundary and journal the rest (plan §9.3).</summary>
    public void StopJobsForExit(TimeSpan wait)
    {
        var active = Services.Jobs.Jobs.Where(j => !j.State.IsFinished()).ToList();
        if (active.Count == 0) return;
        foreach (var j in active) j.Cancel();
        long waitStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        while (Services.Jobs.HasActiveWork && System.Diagnostics.Stopwatch.GetElapsedTime(waitStarted) < wait) Thread.Sleep(25);
    }

    /// <summary>
    /// While jobs run or hex editors hold unsaved work: the optional keep-awake (jobs only), and a shutdown-block
    /// reason naming them at sign-out.
    /// </summary>
    private void UpdateJobActivity()
    {
        int active = Services.Jobs.Jobs.Count(j => !j.State.IsFinished());
        int editors = UnsavedHexEditors().Count;
        Services.Shell.SetKeepAwake(Services.Settings.KeepAwakeDuringJobs && active > 0);
        Services.Shell.SetShutdownBlock(NativeOwner(), active == 0 && editors == 0 ? null : Fmt.Sentences(
            active > 0 ? OperationsMsg.RunningOperationsBlockSignOutText(active) : null, editors > 0 ? OperationsMsg.UnsavedHexEditorsText(editors) : null));
    }

    internal void RefreshSessionActivity() => UpdateJobActivity();

    /// <summary>Windows asks before signing out or shutting down: running operations and unsaved edits hold it so Windows can name them.</summary>
    public bool ShouldBlockSessionEnd => Services.Jobs.HasActiveWork || UnsavedHexEditors().Count > 0;

    // ---- Decisions ------------------------------------------------------------------------------------

    private void EnqueueDecision(PendingDecision decision)
    {
        if (decision.Task.IsCompleted || decision.Job.Token.IsCancellationRequested) return;
        // A rename conflict can finish the inline interaction while its originating panel is still active.
        if (decision.Job.Kind == JobKind.Rename && decision.Request is ConflictRequest &&
            _inlineRenames == 0 && !_showingDecision && !Dialogs.IsOpen &&
            _jobOrigins.TryGetValue(decision.Job, out var origin) &&
            ReferenceEquals(ActiveTab, origin.Tab) && Equals(origin.Tab.Location, origin.Location))
        {
            _ = ReviewDecisionAsync(decision.Job);
            return;
        }
        // Background work never replaces the user's input surface. The job's persistent attention state and
        // Review decision action remain available in both the compact strip and Operations (Ctrl+J).
        Operations.Refresh(decision.Job);
        Operations.UpdateSummary();
        Notify(OperationsMsg.DecisionRequiredText(decision.Job.TitleText));
        // An operation the user is still waiting for is not background work: started from the panel that still has the
        // keyboard, with no key press or click since. Its Review decision… takes the keyboard (Enter or Space opens the
        // review, Esc returns to the panel); Space and Enter otherwise marked or opened the panel's file instead
        // (owner report, 18 December 2026). The review itself still opens only on that explicit key.
        if (_jobOrigins.TryGetValue(decision.Job, out var started) && ReferenceEquals(ActiveTab, started.Tab) &&
            Equals(started.Tab.Location, started.Location) && _inlineRenames == 0 && !_showingDecision && !Dialogs.IsOpen &&
            _view is IDecisionFocusActions focus && _jobStartInput.TryGetValue(decision.Job, out var startInput))
            focus.FocusWaitingDecision(decision.Job, startInput.Value);
    }

    public async Task ReviewDecisionAsync(Job job)
    {
        if (_showingDecision || job.Decision is not { } pending || pending.Task.IsCompleted) return;
        if (Dialogs.IsOpen)
        {
            Notify(OperationsMsg.FinishOpenDialogFirstText);
            return;
        }
        _showingDecision = true;
        try
        {
            var decision = await OperationDialogs.ShowDecisionAsync(this, pending);
            if (job.Request.ExpectedDestinationPath is not null && pending.Request is ConflictRequest)
                LocalCopyConflict.TryAnswer(pending, decision);
            else pending.Resolve(decision);
        }
        finally
        {
            _showingDecision = false;
            // Answering this job's own question is not moving on to other work: its next decision may take the keyboard.
            if (_view is IDecisionFocusActions focus && _jobStartInput.TryGetValue(job, out _))
                _jobStartInput.AddOrUpdate(job, new(focus.InputSerial));
            Operations.Refresh(job);
        }
    }

    // ---- View and edit ----------------------------------------------------------------------------------

    private void ViewFocused(bool hex)
    {
        var tab = ActiveTab;
        if (tab?.Location is null || !tab.Listing.TryGetFocused(out var f) || f.Kind == EntryKind.Parent) return;
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        // A row about something else (a change-journal entry): its report.
        if (f.Tag is IReportedEntry reported)
        {
            new Views.ReportWindow(OperationsMsg.ChangeJournalEntryText, reported.ReportTitle, _ => Task.FromResult(reported.Report()),
                Services.Jobs).Show();
            return;
        }
        if (item.Parent.Scheme == Schemes.Registry && item.Kind == EntryKind.RegistryKey)
        {
            _ = ViewRegistryKeyAsync(item);
            return;
        }
        if (f.IsContainer)
        {
            Notify(OperationsMsg.ViewNeedsFileText());
            return;
        }
        if (item.Parent.Scheme == Schemes.Registry && item.Kind == EntryKind.RegistryValue)
        {
            ViewRegistryValue(item, hex);
            return;
        }
        // F3 honors a per-type View association; Alt+F3 always uses the internal viewer.
        if (!hex && item.FileSystemPath is { } viewPath && TryLaunchAssociation(Associations.View, viewPath)) return;
        _ = ViewItemAsync(item, f.Name, hex, tab);
    }

    /// <summary>
    /// Opens content once on a bounded device worker (a remote item may connect and ask for a password), and hands it
    /// to the viewer, which owns it from then on. Shutdown cancels queued opens; active calls finish before transfer.
    /// </summary>
    private async Task ViewItemAsync(ItemRef item, string name, bool hex, TabViewModel sourceTab)
    {
        // A page the viewer opens on counts its loading from the reader's F3 (I648).
        long askedAt = Environment.TickCount64;
        try
        {
            var provider = Services.Providers.For(item.Parent);
            using var readLease = ProviderReadLease.Capture(Services.Providers, [item.Parent]);
            var source = await Services.Io.RunOwned(provider.GetDeviceKey(item.Parent), Core.Threading.IoPriority.Interactive,
                ct => Core.Content.ArchiveReadOperation.OpenContent(provider, item, new Core.Content.ArchiveReadOperation(ct), null, out _),
                Services.Io.StoppingToken);
            if (Services.Io.IsStopped) { source?.Dispose(); return; }
            if (source is null)
            {
                Notify(OperationsMsg.NoViewableContentText, true);
                return;
            }
            await ViewerLauncher.OpenWithBrowsing(Services, item, source, hex, sourceTab, askedAt);
            if (item.Parent.IsFileSystem) Services.RecordFile(item.Parent, item.Name);
        }
        // A provider's refusal (NotSupportedException) is said too: F3 never ends without a word (I651).
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException
            or NotSupportedException)
        {
            if (CanRequestAdministratorTask && ErrorText.Classify(ex) == ErrorClass.Access &&
                item.FileSystemPath is { } path && AdministratorWindow.LocalVolume(path) is not null)
            {
                await RequestAdministratorTaskAsync(new(AdministratorTaskKind.View) { Paths = [path], Alternate = hex },
                    OperationsMsg.ViewAsAdministrator, OperationsMsg.ViewAsAdministratorQuestionText(PathValue.Local(path)));
                return;
            }
            Notify(OperationsMsg.CannotViewText(name, DescribeViewError(item, ex)), ex is not OperationCanceledException);
        }
    }

    internal static LocalizedText DescribeViewError(ItemRef item, Exception ex)
    {
        if (ex is OperationCanceledException) return OperationsMsg.ViewCanceledText;
        if (item.Parent.IsFileSystem && (item.Flags & EntryFlags.Link) != 0 && ErrorText.Classify(ex) == ErrorClass.NotFound)
            return OperationsMsg.LinkTargetGoneText;
        return ErrorText.Describe(ex);
    }

    private async Task EditFocusedAsync()
    {
        var tab = ActiveTab;
        if (tab?.Location is null || !tab.Listing.TryGetFocused(out var f) || f.Kind == EntryKind.Parent) return;
        var item = tab.Listing.GetItemRef(tab.Listing.FocusedStoreIndex);
        if (item.Parent.Scheme == Schemes.Registry)
        {
            if (item.Kind == EntryKind.RegistryValue) await EditRegistryValueAsync(item);
            else Notify(OperationsMsg.EditValuesOnlyText());
            return;
        }
        if (f.IsContainer)
        {
            Notify(OperationsMsg.EditNeedsFileText());
            return;
        }
        if (item.Parent.Scheme == Schemes.Archive || ZipWorker(item.Parent))
        {
            await EditNativeArchiveMemberAsync(item);
            return;
        }
        if (item.Parent.Scheme == Schemes.Zip)
        {
            await EditArchiveMemberAsync(item);
            return;
        }
        if (item.Parent.Scheme == Schemes.Sftp)
        {
            await EditRemoteFileAsync(item);
            return;
        }
        if (item.FileSystemPath is not { } path)
        {
            Notify(OperationsMsg.NoEditableFilesText(), true);
            return;
        }
        LaunchEditor(path);
        Services.RecordFile(item.Parent, item.Name);
    }

    private void LaunchEditor(string path)
    {
        var configured = Associations.Find(Services.Settings.Associations, Associations.Edit, Path.GetFileName(path)) ?? Services.Settings.Editor;
        if (configured is null && Services.Shell.IsElevated)
        {
            Notify(OperationsMsg.NoEditorChosenElevatedText(ProcessAuthority.Account), true);
            return;
        }
        if (configured is not null && !AdmitConfiguredExternalTool(configured)) return;
        var tool = configured ?? ToolLauncher.DetectEditor();
        try
        {
            var result = ToolLauncher.Launch(tool, new ToolContext([path], Path.GetDirectoryName(path)!, ActiveTarget()?.Path), Services.Paths.TempDirectory);
            if (result.Warning is not null) Notify(result.Warning);
        }
        catch (ToolLaunchException ex)
        {
            Notify(ErrorText.ForPeople(ex), true);
        }
    }

    private Location? ActiveTarget() => Workspace.ActiveTarget?.ActiveTab?.Location;

    /// <summary>
    /// User settings are writable by the ordinary account, so a high-token process cannot infer who chose a tool. Root on
    /// Linux or macOS, which may read its user's settings (sudo keeps HOME on many systems), is refused the same (review
    /// finding R-M12).
    /// </summary>
    private bool AdmitConfiguredExternalTool(ToolDefinition tool)
    {
        if (!Services.Shell.IsElevated) return true;
        Notify(OperationsMsg.ExternalToolRefusedElevatedText(ProcessAuthority.Account, tool.Name), true);
        return false;
    }

    /// <summary>Runs the per-type association for an intent when one matches the file name; false otherwise.</summary>
    internal bool TryLaunchAssociation(string intent, string path)
    {
        if (Associations.Find(Services.Settings.Associations, intent, Path.GetFileName(path)) is not { } tool) return false;
        if (!AdmitConfiguredExternalTool(tool)) return true;
        try
        {
            var result = ToolLauncher.Launch(tool, new ToolContext([path], Path.GetDirectoryName(path)!, ActiveTarget()?.Path), Services.Paths.TempDirectory);
            if (result.Warning is not null) Notify(result.Warning);
        }
        catch (ToolLaunchException ex)
        {
            Notify(ErrorText.ForPeople(ex), true);
        }
        return true;
    }

    // ---- Clipboard ---------------------------------------------------------------------------------------

    private async Task CopyUncPathsAsync()
    {
        var sel = ActiveTab?.Listing.GetSelection();
        if (sel is null || sel.Count == 0 || View.Clipboard is null) return;
        var lines = ActualUncPaths(sel.Select(s => s.FileSystemPath), Services.Shell.ToUncPath);
        if (lines.Count == 0)
        {
            Notify(OperationsMsg.NoUncPathsText);
            return;
        }
        await TextClipboard.SetExactAsync(View.Clipboard, string.Join(Environment.NewLine, lines));
        Notify(OperationsMsg.UncPathsCopiedText(lines.Count));
    }

    internal static List<string> ActualUncPaths(IEnumerable<string?> paths, Func<string, string> convert) =>
        paths.Where(p => p is not null).Select(p => convert(p!)).Where(PathUtil.IsUncPath).ToList();

    /// <summary>Handles files dropped onto a panel: the drop target is the explicit destination.</summary>
    internal async Task DropItemsAsync(PanelViewModel panel, DropTargetAdmission.Offer offered,
        TabViewModel sourceTab, Location sourceLocation, IReadOnlyList<ItemRef> items)
    {
        if (items.Count == 0 || items.Count > DragExport.MaxItems || sourceTab.Listing.IsDisposed ||
            sourceTab.Listing.State != ListingState.Complete || sourceTab.Listing.IsPartial ||
            sourceTab.Listing.LastRefreshError is not null || sourceTab.Location != sourceLocation ||
            sourceLocation.Scheme != Schemes.ResultSet && items.Any(i => !i.Parent.Equals(sourceLocation)))
        {
            Notify(OperationsMsg.DragSourceChangedText, true);
            return;
        }
        var move = offered.Effect == Avalonia.Input.DragDropEffects.Move;
        var (current, refusal) = DropTargetAdmission.Check(panel, true, move, ownDrag: true, ownItems: true,
            ownSource: sourceLocation, sourceItems: items);
        if (current is null || !DropTargetAdmission.SameTarget(offered, current))
        {
            Notify(current is null ? refusal! : DropTargetAdmission.ChangedTargetMessage, true);
            return;
        }
        if (offered.Destination.IsFileSystem && !await Task.Run(() => Directory.Exists(offered.Destination.Path)))
        {
            Notify(OperationsMsg.DropFolderUnavailableText, true);
            return;
        }
        if (sourceLocation.Scheme == Schemes.Registry)
        {
            if (move) { Notify(OperationsMsg.RegistryDragCopiesText(), true); return; }
            await CopyRegistryItemsAsync(items, offered.Destination);
            return;
        }
        if (offered.Destination.Scheme == Schemes.Registry)
        {
            Notify(OperationsMsg.UseRegistryImportText, true);
            return;
        }
        if (sourceLocation.Scheme == Schemes.Computer)
        {
            await DropDriveContentsAsync(items, offered.Destination, move);
            return;
        }
        if (items.All(i => i.Parent.Equals(offered.Destination)))
        {
            Notify(OperationsMsg.DroppedItemsAlreadyHereText);
            return;
        }
        await TransferAsync(move ? JobKind.Move : JobKind.Copy, items, offered.Destination, sourceTab);
    }

    private async Task DropDriveContentsAsync(IReadOnlyList<ItemRef> items, Location destination, bool move)
    {
        if (move) { Notify(OperationsMsg.DriveCopiedNotMovedText(), true); return; }
        if (!destination.IsFileSystem || items.Count != 1 || items[0].Kind != EntryKind.Drive ||
            !OperatingSystem.IsWindows() || items[0].Name.Length != 2 ||
            !char.IsLetter(items[0].Name[0]) || items[0].Name[1] != ':')
        {
            Notify(OperationsMsg.DropOneDriveText, true);
            return;
        }
        string root = items[0].Name + Path.DirectorySeparatorChar;
        if (!await Task.Run(() => Directory.Exists(root)))
        {
            Notify(OperationsMsg.DriveUnavailableText, true);
            return;
        }
        if (PathUtil.IsSameOrUnder(destination.Path, root))
        {
            Notify(OperationsMsg.DriveIntoItselfText, true);
            return;
        }
        string folderName = OperationsMsg.DriveFolderName(char.ToUpperInvariant(items[0].Name[0]).ToString());
        if (!await Dialogs.ConfirmAsync(OperationsMsg.CopyEntireDrive,
            OperationsMsg.CopyDriveQuestion(PathValue.Local(root), folderName, PathValue.Local(destination.Path)),
            OperationsMsg.ReviewDriveCopy)) return;
        // An empty child name denotes the root itself; the reviewed new name is the destination folder.
        var source = new ItemRef(Location.FileSystem(root), string.Empty, EntryKind.Directory);
        var request = await OperationDialogs.ShowTransferAsync(this, new TransferDialogInput(JobKind.Copy,
            [source], OperationsMsg.DriveContentsText(PathValue.Local(root)), Path.Combine(destination.Path, folderName),
            OperationsMsg.DropTargetText, 0, false) { InitialLocation = destination, BaseLocation = Location.FileSystem(root) });
        if (request?.ResolvedDestination is not { } resolved) return;
        if (!resolved.IsFileSystem || PathUtil.IsSameOrUnder(resolved.Path, root))
        {
            Notify(OperationsMsg.DriveDestinationMustBeElsewhereText, true);
            return;
        }
        Services.Jobs.Submit(new JobRequest { Kind = JobKind.Copy, Sources = [source], Destination = resolved,
            NewName = request.NewName ?? folderName, Options = request.Options,
            Mode = request.Queue ? QueueMode.Queue : QueueMode.Start });
    }

    /// <summary>Handles files dropped onto a panel: the drop target is the explicit destination.</summary>
    internal async Task DropFilesAsync(PanelViewModel panel, DropTargetAdmission.Offer offered, IReadOnlyList<string> paths)
    {
        // Only FileCat's own drag is offered as a Move.
        bool move = offered.Effect == Avalonia.Input.DragDropEffects.Move;
        // Dragged out of an archive, a server or a device, FileCat drops the copies it made to drag them: moving those
        // would leave the originals where they are.
        if (move && paths.Any(p => Core.Operations.DragStaging.IsStaged(p, Services.Paths.TempDirectory)))
        {
            Notify(DropTargetAdmission.StagedMoveRefusal, true);
            return;
        }
        var (current, refusal) = DropTargetAdmission.Check(panel, paths.Count > 0, move, ownDrag: move);
        if (current is null || !DropTargetAdmission.SameTarget(offered, current))
        {
            Notify(current is null ? refusal! : DropTargetAdmission.ChangedTargetMessage, true);
            return;
        }
        bool available = !offered.Destination.IsFileSystem ||
            await Task.Run(() => Directory.Exists(offered.Destination.Path));
        (current, refusal) = DropTargetAdmission.Check(panel, paths.Count > 0, move, ownDrag: move);
        if (!available || current is null || !DropTargetAdmission.SameTarget(offered, current))
        {
            Notify(!available ? OperationsMsg.DropFolderGoneText() : current is null ? refusal! : DropTargetAdmission.ChangedTargetMessage, true);
            return;
        }
        var dest = offered.Destination;
        var items = await Task.Run(() => paths.Select(p => ItemRef.ForFileSystemPath(p,
            Directory.Exists(p) ? EntryKind.Directory : EntryKind.File)).ToList());
        (current, refusal) = DropTargetAdmission.Check(panel, true, move, ownDrag: move);
        if (current is null || !DropTargetAdmission.SameTarget(offered, current))
        {
            Notify(current is null ? refusal! : DropTargetAdmission.ChangedTargetMessage, true);
            return;
        }
        Workspace.Activate(panel);
        if (items.All(i => i.Parent.Equals(dest)))
        {
            Notify(OperationsMsg.DroppedItemsAlreadyHereText);
            return;
        }
        var request = await OperationDialogs.ShowTransferAsync(this, new TransferDialogInput(move ? JobKind.Move : JobKind.Copy, items, SizeSummary(items),
            AppendSeparator(dest.Path), OperationsMsg.PanelAsDropTargetText(panel.Number), 0, false)
        { BaseLocation = dest, InitialLocation = dest });
        if (request is null) return;
        var destLocation = request.ResolvedDestination;
        var newName = request.NewName;
        if (destLocation is null) { Notify(OperationsMsg.DestinationChangedText, true); return; }
        Services.Jobs.Submit(new JobRequest { Kind = move ? JobKind.Move : JobKind.Copy, Sources = items, Destination = destLocation, NewName = newName, Options = request.Options, Mode = request.Queue ? QueueMode.Queue : QueueMode.Start });
    }

    // ---- Checksums ---------------------------------------------------------------------------------------

    private async Task ChecksumAsync()
    {
        var sel = ActiveTab?.Listing.GetSelection();
        if (sel is null || sel.Count == 0) return;
        var files = sel.Where(s => !s.IsContainer && s.FileSystemPath is not null).ToList();
        if (files.Count == 0)
        {
            Notify(OperationsMsg.ChecksumsNeedFilesText);
            return;
        }
        // A manifest is recognized, never verified automatically: ask which of the two is meant.
        if (files.All(f => Core.Operations.ChecksumManifests.IsManifestName(f.Name)))
        {
            var choice = await Dialogs.ShowCustomAsync(OperationsMsg.ChecksumManifestTitle,
                new Avalonia.Controls.TextBlock
                {
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 560,
                    Text = files.Count == 1 ? OperationsMsg.ManifestListsChecksumsText(files[0].Name) : OperationsMsg.ManifestsListChecksumsText(files.Count),
                },
                [new DialogButton(DialogContractsMsg.Cancel, "cancel", IsCancel: true), new DialogButton(OperationsMsg.ChecksumTheManifest, "compute"),
                 new DialogButton(OperationsMsg.VerifyListedFiles, "verify", IsDefault: true)]);
            if (choice as string is null or "cancel") return;
            if (choice as string == "verify")
            {
                await VerifyChecksumsAsync(files);
                return;
            }
        }
        await OperationDialogs.ShowChecksumsAsync(this, files.Select(f => f.FileSystemPath!).ToList());
    }

    private void ConnectDrive(bool connect)
    {
        var error = connect ? Services.Shell.ConnectNetworkDrive(NativeOwner()) : Services.Shell.DisconnectNetworkDrive(NativeOwner());
        if (error is not null) Notify(error, true);
        foreach (var p in Workspace.Panels)
            foreach (var t in p.Tabs)
                if (t.Location?.Scheme == Schemes.Computer) t.Refresh();
    }

    internal nint NativeOwner() => View.TopLevel?.TryGetPlatformHandle()?.Handle ?? 0;

    internal async Task<bool> SignInToServerAsync(string server)
    {
        var error = await Task.Run(() => Services.Shell.SignIn(server, NativeOwner()));
        if (error is null) return true;
        Notify(error, true);
        return false;
    }

    /// <param name="exact">The text is the person's own or a command, and no text of a window.</param>
    internal void CopyTextToClipboard(string text, bool exact = false)
    {
        if (View.Clipboard is { } clipboard) _ = exact ? TextClipboard.SetExactAsync(clipboard, text) : TextClipboard.SetTextAsync(clipboard, text);
    }
}
