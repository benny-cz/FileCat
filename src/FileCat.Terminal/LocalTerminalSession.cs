using System.Collections.Concurrent;
using System.Globalization;
using FileCat.Transfers;
using FileCat.Core.Commands;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Listing;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.Selection;
using FileCat.Core.State;
using FileCat.Core.Threading;
using FileCat.Recovery;
using FileCat.Platform.Windows;
using FileCat.Platform.Windows.Mtp;
using FileCat.Platform.Windows.Permissions;

namespace FileCat.Terminal;

internal enum TerminalMouseAction { Focus, ToggleMark, WheelUp, WheelDown, Open }

internal sealed partial class LocalTerminalSession : IDisposable
{
    private enum Page { Panels, Properties, HiddenData, PermissionInspect, PermissionGrantForm, PermissionGrantReview, PosixAclInspect, PosixAclGrantForm, PosixAclGrantReview, DarwinAclInspect, PermissionModeEdit, PermissionModeReview, RegistryEvidence, RegistryCreateForm, RegistryCreateReview, RegistryDeleteValueReview, RegistryDeleteKeyReview, RegistryNewValueName, RegistryNewValueData, RegistryNewValueReview, RegistryEditValueData, RegistryEditValueReview, RegistryRenameValueName, RegistryRenameValueReview, RegistryRenameKeyName, RegistryRenameKeyReview, RegistryCopyValueReview, RegistryCopyKeyReview, Actions, Filter, MarkMask, PanelFind, Location, Sort, CreateItem, MtpCreateReview, MtpUploadReview, MtpRenameReview, MtpDeleteReview, Capturing, Review, Operations, OperationDetail, Decision, Interrupted, CleanupConfirm, ArchiveRecovery, Viewer, ViewerSearch, ViewerGoTo, RecoveryEvidence, RecoverySearch, DeviceScanReview, HexEdit, HexValue, HexValueReview, HexGoTo, HexSaveReview, HexSaveAs, HexSaveAsReview, HexSaving, HexInterrupted, HexExitReview, HexRecoveryList, HexRecoveryDetail, HexRecoveryApplying, Help, Quit, DeleteReview, UndoReview, KeyCapture, SearchForm, SearchResults, WorkingSets, Checksums, CompareForm, Comparing, FileDiff, BulkRename, ExtractReview, PackReview, SyncReview, DiskUsage, DiskUsageExportPath, DiskUsageExportReview, DiskUsageExporting, ArchiveOpening, ArchivePassword, ArchiveEdit, ArchiveFolder, ArchiveDelete, ArchiveAdd, RemotePrompt, RemoteMutationReview, RemoteTransferReview, RemoteEdit, RetainedEdits, FullNames, ThemePicker, Hotlist, LinkReview, CommandLine, OpenerReview }
    private readonly ITerminalSessionPaths _paths;
    private readonly bool _elevatedReadOnly;
    private readonly TerminalPromptHistory _history;
    private readonly OwnerDispatcher _owner;
    private readonly DeviceIoScheduler _io = new();
    private readonly JobManager _jobs;
    private readonly object _admission = new();
    private readonly ProviderRegistry _providers;
    private readonly RecoveryProvider _recovery;
    private readonly IndexMemoryBudget _indexBudget;
    private readonly ListingModel[] _panels;
    private readonly List<PanelTab>[] _tabs = [[], []];
    private readonly int[] _tabIndex = new int[2];
    private readonly int[] _top = new int[2];
    private readonly Keymap _keymap;
    private readonly ConcurrentDictionary<Job, (ListingModel Listing, Location Location, long MarkRevision)> _origins = new();
    private readonly ConcurrentDictionary<Job, Location> _referenceMoveOrigins = new();
    private readonly ConcurrentQueue<Job> _finished = new();
    private readonly ConcurrentQueue<Job> _admissionRolledBack = new();
    private readonly ConcurrentQueue<Job> _retired = new();
    private readonly Dictionary<Job, TerminalRootEvidence> _rootEvidence = [];
    private readonly Dictionary<Job, ProgressEstimator> _operationProgress = [];
    private int _active, _jobIndex, _interruptedIndex, _artifactIndex, _rootIndex;
    private Job? _operationDetailJob;
    private Job? _lastOperationsNewestJob;

    /// <summary>
    /// The job Operations has selected, by identity (M-68): finished jobs are trimmed from the list when another is submitted,
    /// so a row number can come to name another job while the list is read.
    /// </summary>
    private Job? _selectedJob;
    private bool _operationIssues;
    private int _operationRootIndex, _operationIssueIndex;
    private int _width = 80, _height = 24;
    private string _statusText = "";
    /// <summary>The key, by <see cref="_inputSerial"/>, during or after which the message was set (L-29).</summary>
    private long _statusSerial;
    /// <summary>Whether a key set the message, rather than an outcome that arrived on its own (L-29).</summary>
    private bool _statusByKey;
    /// <summary>How many key or paste handlers are running: a message set meanwhile belongs to that key.</summary>
    private int _keyDepth;
    /// <summary>
    /// The message line. It belongs to the key that set it (L-29): on the panels and in disk usage any later key ends it,
    /// and a key that returns to the panels ends one that an earlier key set on another page (M-31). An outcome that
    /// arrives on its own (a job, a compare or a discard that finished under Help) stays until the panels take a key.
    /// </summary>
    private string _status
    {
        get => _statusText;
        set
        {
            _statusText = value; _statusEscaped = false; _statusSerial = _inputSerial; _statusByKey = _keyDepth > 0;
            // Release-test-only: a trace reads each message (terminal gate 1); nothing in an ordinary build.
            if (value.Length > 0) Core.Diagnostics.TraceCheckpoints.Record("status " + value);
        }
    }
    /// <summary>Whether <see cref="_status"/> is already evidence: FileCat's words around names and paths that were escaped
    /// as the message was made (H-17). Escaped again they read doubled: <c>C:\\Users</c> on Windows, <c>\\u{202E}</c>.</summary>
    private bool _statusEscaped;

    /// <summary>A message whose every outside part is already evidence (a path as PathEvidence writes it, a name as
    /// NameEvidence does, any other outside text through Evidence): it is shown as it is (H-17).</summary>
    private void StatusEvidence(string escaped)
    {
        _status = escaped;
        _statusEscaped = true;
    }

    /// <summary>The message as the screen shows it: escaped as evidence once, never twice (H-17).</summary>
    private string StatusShown => _statusEscaped ? _statusText : TerminalText.Evidence(_statusText);

    /// <summary>
    /// Adds FileCat's own words (or other raw text) to the status: the result is evidence, the status escaped as it shows
    /// and the words escaped once, so an evidence status before them is not escaped a second time (H-17).
    /// </summary>
    private void AppendStatus(string text) =>
        StatusEvidence(_statusText.Length == 0 ? TerminalText.Evidence(text) : StatusShown + " " + TerminalText.Evidence(text));

    /// <summary>
    /// A page's message that knows, as the status does, whether it is evidence already (H-17). <see cref="Text"/> takes raw
    /// text (FileCat's words with outside text in them); <see cref="SetEvidence"/> takes a message whose outside parts were
    /// escaped as it was made; <see cref="Shown"/> is it escaped exactly once.
    /// </summary>
    private sealed class PageMessage
    {
        private string? _text;
        private bool _escaped;

        internal string? Text
        {
            get => _text;
            set { _text = value; _escaped = false; }
        }

        internal void SetEvidence(string escaped)
        {
            _text = escaped;
            _escaped = true;
        }

        internal string? Shown => _text is null ? null : _escaped ? _text : TerminalText.Evidence(_text);
    }
    /// <summary>The literal text of the active one-line prompt.</summary>
    private string FieldText => _field.Text;
    private LocalCopyDraft? _draft;
    private LocalCopyReview? _review;
    private bool _duplicateReview;
    private bool _renameReview;
    private JobKind _transferKind = JobKind.Copy;
    private LocalCopyDestinationMode _mode;
    private VerifyMode _verify;
    private long _rate;
    private bool _hidden, _flatten, _suggested, _applyToAll, _exitWhenIdle, _disposed;
    private bool _sizeBlockedApproval;
    private volatile bool _foregroundLost;
    private int _probeGeneration, _interruptedGeneration;
    private int _captureGeneration, _captureCount;
    private CancellationTokenSource? _captureStop;
    private PendingDecision? _decision;
    private IReadOnlyList<InterruptedJob> _interrupted = [];
    /// <summary>Jobs whose journals ended in the last day, newest first: what a restart shows when nothing is interrupted.</summary>
    private IReadOnlyList<string> _recentlyEnded = [];
    private CopyArtifactPresence[][] _artifactPresence = [];
    private CopyDirectoryPresence[][] _directoryPresence = [];
    private DirectCopyCleanupReview? _cleanupReview;
    private PendingDirectCopyCleanupReview? _pendingCleanupReview;
    private JobManager.DirectCopyCleanupAdmission? _cleanupAdmission;
    private Task? _cleanupTask;
    private InterruptedJob? _cleanupJob;
    private volatile bool _cleanupBusy;
    private string _interruptedMessage = "";

    /// <summary>
    /// A cleanup's outcome and the path it kept (M-42): shown whole, wrapped, until the next action; navigation keys keep it,
    /// and F3 shows it in full.
    /// </summary>
    private string? _cleanupOutcome, _cleanupRetained;

    /// <summary>
    /// Where the Interrupted page's journal scan is (H-11): an empty list means "none found" only once the scan finished.
    /// While it runs, or after it was refused, the page says so instead.
    /// </summary>
    private enum InterruptedScan { Scanning, Failed, Done }

    private InterruptedScan _interruptedScan = InterruptedScan.Done;
    private string _interruptedScanProblem = "";

    /// <summary>Runs on the scan's thread before the journals are read: tests hold the scan there, or refuse it.</summary>
    internal Action? BeforeInterruptedScanForTests { get; set; }

    /// <summary>Tests: the home folder that ~ and a typed ~ stand for, in place of the account's.</summary>
    internal string? HomeForTests { get; set; }
    private TerminalContentViewer? _viewer;
    private string _viewerMessage = "";
    private string _viewerOpened = "Read-only held file", _viewerSubject = "held file";
    /// <summary>A warning about the viewed content itself, shown in place of the header rule while the viewer is open.</summary>
    private string? _viewerCaution;
    private long _viewerNextOffset;
    private int _viewerGeneration;
    private int _viewerSearchGeneration;
    private CancellationTokenSource? _viewerSearchStop;
    private string? _viewerSearchPattern;
    private long _viewerSearchMatch = -1;
    private int _viewerGoGeneration;
    private CancellationTokenSource? _viewerGoStop;
    private bool _viewerPolling;
    private long _viewerPollDue;
    private Page _viewerReturn = Page.Panels;
    private string? _panelFindPattern;
    private int _panelFindGeneration;
    private CancellationTokenSource? _panelFindStop;
    // The S prompt jumps as it is typed (M-48): the listing and the item it opened on, and the search for the text so far.
    // The item is kept by name (null for the parent row), so a refresh that moves rows meanwhile still finds it; the row it
    // had is the fallback once it is gone.
    private ListingModel? _panelFindListing;
    private (string? Name, int Row) _panelFindOrigin = (null, -1);
    private int _panelJumpGeneration;
    private CancellationTokenSource? _panelJumpStop;
    private string? _panelFindProblem;
    private int _helpOffset;
    private (int Offset, string Heading)[] _helpSections = [];
    // Help's own search (M-49): its field, so the page under Help keeps what was typed there; the text sought, the line found
    // and what the search said; and the section Help opens at, the one about the page it covers.
    private readonly TerminalTextField _helpField = new();
    private bool _helpSearching;
    // The open prompt's direction (? searches backward) and the last search's, which n follows and N reverses (M-47).
    private bool _helpPromptBackward, _helpSearchBackward;
    private string? _helpPattern;
    private string? _helpMessage;
    private int _helpFoundLine = -1;
    private string? _helpOpenAt;
    private (int Offset, string Text)[] _helpParagraphs = [];
    private ChangeMonitor? _activeMonitor;
    private FolderPoller? _activePoller;
    private int _watchGeneration;
    private bool _folderDirty;
    private readonly List<PanelVisit>[] _back = [[], []], _forward = [[], []];
    private sealed record PanelVisit(Location Location, string? FocusName);
    private sealed class PanelTab(ListingModel listing)
    {
        internal ListingModel Listing { get; } = listing;
        internal List<PanelVisit> Back { get; } = [];
        internal List<PanelVisit> Forward { get; } = [];
        internal Dictionary<Location, PreparedLocation> ArchiveViews { get; } = [];
        internal int Top { get; set; }

        /// <summary>The tab whose R opened this one on a disk image: leaving the image's top returns there.</summary>
        internal PanelTab? OpenedFrom { get; set; }
        internal void CloseArchiveViews()
        {
            foreach (var view in ArchiveViews.Values) view.Dispose();
            ArchiveViews.Clear();
        }
    }
    private Location? _createParent;
    private JobKind _createKind = JobKind.CreateDirectory;
    private DestinationPathReview? _createEvidence;
    private string? _createProblem;
    private int _createGeneration;

    internal LocalTerminalSession(ITerminalSessionPaths paths, OwnerDispatcher owner, IFileSystemOperations? files = null,
        Func<IFileSystemOperations, ProviderRegistry, JobManager>? jobFactory = null)
    {
        _paths = paths;
        _elevatedReadOnly = paths.ElevatedReadOnly;
        _owner = owner;
        _history = new TerminalPromptHistory(paths.PromptHistoryPath);
        _history.SaveFailed += problem => _owner.TryPost(() =>
        { if (!_disposed) { StatusEvidence("Prompt history could not be saved: " + TerminalText.Evidence(problem)); Changed?.Invoke(); } });
        _indexBudget = new(paths.ListingIndexBudgetBytes ?? 512L * 1024 * 1024);
        _providers = new ProviderRegistry();
        var jobFiles = files ?? paths.FileOperations ?? new UnixFileOperations();
        _commandFiles = jobFiles;
        _commandSettingsPath = TerminalCommandSettings.PathBeside(paths.KeyOverridesPath);
        _commandSettings = TerminalCommandSettings.Read(_commandSettingsPath, out string? commandNotice);
        var local = paths.LocalProvider ?? new PortableFileSystemProvider();
        _providers.Register(local);
        if (OperatingSystem.IsWindows())
        {
            _providers.Register(new WindowsRegistryProvider());
            WindowsRegistryJobs.Register();
            _mtp = new MtpProvider();
            _providers.Register(_mtp);
            MtpJobs.Register();
        }
        RegisterArchives(local, jobFiles);
        _recovery = new RecoveryProvider
        {
            GetSourceIdentity = path => jobFiles.GetFileIdentity(jobFiles.GetFinalPath(path) ?? path),
            GetOpenedSourceIdentity = jobFiles.GetOpenedFileIdentity,
            // The terminal's own words for the deeper searches it offers with G (the desktop's name its Tools menu).
            SearchHint = RecoverySearchHintText,
        };
        _providers.Register(_recovery);
        RegisterDeviceRecovery();
        RegisterRemote();
        _panels = [NewListing(0), NewListing(1)];
        _tabs[0].Add(new PanelTab(_panels[0]));
        _tabs[1].Add(new PanelTab(_panels[1]));
        _back[0] = _tabs[0][0].Back;
        _back[1] = _tabs[1][0].Back;
        _forward[0] = _tabs[0][0].Forward;
        _forward[1] = _tabs[1][0].Forward;
        _jobs = jobFactory is not null ? jobFactory(jobFiles, _providers) : paths is WindowsTerminalPaths windows
            ? windows.CreateJobs(jobFiles, _providers)
            : paths is InstalledTerminalPaths or MacTerminalPaths
            ? FileCat.Archives.Writing.ArchiveMutationHost.CreateUnixJobs(jobFiles, _providers, paths.Journals,
                paths.MutationOwner, paths.HeldJournals)
            : OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
                ? JobManager.WithUnixPermissions(jobFiles, _providers, paths.Journals, paths.MutationOwner, paths.HeldJournals)
                : JobManager.WithMutationOwner(jobFiles, _providers, paths.Journals, paths.MutationOwner, paths.HeldJournals);
        if (paths.WorkingSetsFile is { } workingFile)
        {
            var resultProvider = new ResultSetProvider(_providers, _jobs.FileOperations);
            _providers.Register(resultProvider);
            _workingSetStore = new WorkingSets(workingFile, resultProvider, paths.MutationOwner);
            _workingSetStore.SaveFailed += error => _owner.TryPost(() =>
            { if (!_disposed) { _status = "Working sets could not be saved: " + error.Message; Changed?.Invoke(); } });
        }
        FileCat.Archives.Writing.ArchiveMutationHost.BindProviders(_jobs, _zip!, _archives!);
        _jobs.JobChanged += _ => _owner.Post(Update);
        _jobs.JobFinished += job =>
        {
            BeginRemoteEditAcknowledgment(job);
            BeginArchiveEditAcknowledgment(job);
            _finished.Enqueue(job);
            _owner.Post(Update);
        };
        _jobs.JobRemoved += job =>
        {
            _retired.Enqueue(job);
            _owner.Post(Update);
        };
        _jobs.JobAdmissionRolledBack += job =>
        {
            _admissionRolledBack.Enqueue(job);
            _owner.Post(Update);
        };
        var registry = CommandRegistry.CreateDefault();
        var overrides = TerminalKeyOverrides.Load(paths.KeyOverridesPath, registry, out _keyProblem, out var navigation);
        _keymap = new Keymap(registry, overrides);
        _keyOverridesLoaded = overrides is not null;
        // Vi keys and the movement chords the file gave (M-47), beside the shared commands' bindings.
        _viKeys = navigation.Vi;
        if (navigation.Vi || navigation.Moves.Count > 0) _moves = new TerminalMoves(navigation.Vi, navigation.Moves, _keymap);
        int conflicts = KeyConflicts.Count;
        string? keyNotice = _keyProblem ?? (conflicts > 0
            ? $"{Many(conflicts, "key binding conflict")}; F1 then K shows " + (conflicts == 1 ? "it." : "them.") : null);
        // Both are evidence already: a start folder's note names its paths as evidence, a key file's problem its parts.
        StatusEvidence(string.Join(" ", new[] { paths.StartupNotice, keyNotice, commandNotice }.Where(part => !string.IsNullOrEmpty(part))));
        NoticeEndedWork();
        _panels[0].Load(Location.FileSystem(paths.Left));
        _panels[1].Load(Location.FileSystem(paths.Right));
        WatchActivePanel();
#if FILECAT_TEST_HOOKS
        // Release-test-only (terminal gate 1's traces): R on the traced device once the panels settled, as a person would.
        if (Environment.GetEnvironmentVariable("FILECAT_TRACE_DEVICE") is { Length: > 0 } traced &&
            Core.Diagnostics.TraceCheckpoints.Folder() is not null)
            _ = Task.Delay(2000).ContinueWith(_ => _owner.TryPost(() => { if (!_disposed) BeginDeviceScan(traced); }));
#endif
    }

    internal event Action? Changed;
    internal event Action? StopRequested;
    internal event Action? SuspendRequested;
    /// <summary>Ctrl+R: clear and redraw every cell, for text another program wrote over the screen.</summary>
    internal event Action? RepaintRequested;

    private ListingModel Active => _panels[_active];
    internal IReadOnlyList<Job> Jobs => _jobs.Jobs;
    internal bool ActiveListingReady => Active.State == ListingState.Complete && !Active.IsRefreshing && Active.Issues.Count == 0;
    internal bool TargetListingReady => Target.State == ListingState.Complete && !Target.IsRefreshing && Target.Issues.Count == 0;
    private ListingModel Target => _panels[1 - _active];
    private IEnumerable<PanelTab> AllTabs => _tabs.SelectMany(side => side);
    private bool CanAccept => _width >= 60 && _height >= 18;

    /// <summary>
    /// Below 60 x 18 and down to 40 x 12, as tmux splits and phone SSH clients are (M-46): one panel browses, the viewer
    /// reads, and Help and Quit show. Every other page, reviews and approvals among them, waits behind the resize notice.
    /// </summary>
    private bool Compact => !CanAccept && _width >= 40 && _height >= 12;

    private static bool CompactPage(Page page) =>
        page is Page.Panels or Page.Viewer or Page.ViewerSearch or Page.ViewerGoTo or Page.Help or Page.Quit;

    /// <summary>
    /// The panels' keys in a compact terminal: moving, opening and going up, switching panels, viewing, and Help with F1 or
    /// ?, the route of a host that keeps F1 (H-14).
    /// </summary>
    private static bool CompactPanelKey(KeyChord key, string? text) =>
        key.Mods == KeyMods.None && key.Key is "Up" or "Down" or "PageUp" or "PageDown" or "Home" or "End" or "Enter" or
            "Back" or "Tab" or "F3" or "F1" || key == new KeyChord("R", KeyMods.Ctrl) ||
        text == "?" && key.Mods is KeyMods.None or KeyMods.Shift;

    /// <summary>Pages whose approval waits while the terminal is too small: the notice says so only there (L-28).</summary>
    private static bool HasApproval(Page page) => Submits(page) || SubmitsWithLetter(page);
    /// <summary>What keeps FileCat from quitting at once: one list, which HasActiveWork reads and Quit names (M-60).</summary>
    internal readonly record struct ActiveWork(bool Jobs, int Working, int Deciding, bool PanelUpdates, bool Cleanup,
        bool ArchiveRecovery, bool ServerQuestion, bool RemoteEdit, bool ArchiveEdit, bool ArchiveFolder, bool ArchiveDelete,
        bool ArchiveAdd, bool HexSave, bool HexRecovery, bool UsageExport)
    {
        internal bool Any => Jobs || Working + Deciding > 0 || PanelUpdates || Cleanup || ArchiveRecovery || ServerQuestion ||
            RemoteEdit || ArchiveEdit || ArchiveFolder || ArchiveDelete || ArchiveAdd || HexSave || HexRecovery || UsageExport;
    }

    private ActiveWork CurrentWork()
    {
        var jobs = _jobs.Jobs;
        int deciding = jobs.Count(job => job.State == JobState.AwaitingDecision);
        return new(_jobs.HasActiveWork, jobs.Count(job => !job.State.IsFinished()) - deciding, deciding,
            !_origins.IsEmpty || !_finished.IsEmpty || !_admissionRolledBack.IsEmpty, _cleanupBusy, ArchiveRecoveryWorkActive,
            _remote?.Interaction.HasPendingQuestion == true, RemoteEditWorkActive, ArchiveEditWorkActive, ArchiveFolderWorkActive,
            ArchiveDeleteWorkActive, ArchiveAddWorkActive, _hex?.Busy == true, _hexRecovery?.Busy == true,
            _usageExport is { Started: true });
    }

    /// <summary>
    /// Each piece of work in <paramref name="work"/>, in words, for Quit; <c>Yours</c> marks work that waits for the person.
    /// Each fits one row at 60 columns, and every source at once fits the 14 rows Quit has at 60×18.
    /// </summary>
    internal static IEnumerable<(string Text, bool Yours)> QuitReasons(ActiveWork work)
    {
        if (work.Working > 0) yield return ($"{Many(work.Working, "job")} still working.", false);
        if (work.Deciding > 0) yield return ($"{Many(work.Deciding, "job")} waiting for your decision; F12 opens Operations.", true);
        if (work.Jobs && work.Working + work.Deciding == 0) yield return ("Jobs are finishing their records.", false);
        // A working job holds its panel's origin until it ends: named only when no job is still working or deciding.
        if (work.PanelUpdates && work.Working + work.Deciding == 0) yield return ("Finished jobs are still updating the panels.", false);
        if (work.Cleanup) yield return ("A copy cleanup is still checking or removing its artifact.", false);
        if (work.ArchiveRecovery) yield return ("An archive recovery is still working.", false);
        if (work.ServerQuestion) yield return ("A server question waits for you; F12 opens Operations.", true);
        if (work.RemoteEdit) yield return ("Private edit work is still finishing.", false);
        if (work.ArchiveEdit) yield return ("An archive edit is still being written.", false);
        if (work.ArchiveFolder) yield return ("A new archive folder is still being written.", false);
        if (work.ArchiveDelete) yield return ("An archive member removal is still being written.", false);
        if (work.ArchiveAdd) yield return ("An archive addition is still being written.", false);
        if (work.HexSave) yield return ("The hex editor is still saving.", false);
        if (work.HexRecovery) yield return ("A hex recovery is still working.", false);
        if (work.UsageExport) yield return ("A disk usage report is still being written.", false);
    }

    // A job can reach its terminal state just before JobFinished posts its origin/working-set update.
    // Keep exit-when-idle and callers waiting until that owner-loop completion is applied.
    internal bool HasActiveWork => CurrentWork().Any;
    private bool IsEditing => !Covered && IsEditingPage;

    private bool IsEditingPage => _page is Page.Filter or Page.MarkMask or Page.PanelFind or Page.Location or Page.CreateItem or Page.MtpCreateReview or Page.MtpRenameReview or Page.MtpDeleteReview or Page.Review or Page.PackReview or Page.RemoteMutationReview or Page.ViewerSearch or Page.ViewerGoTo or Page.PermissionModeEdit or Page.PermissionGrantForm or Page.PosixAclGrantForm ||
        _page == Page.DeleteReview && _deletePermanent || _page == Page.SyncReview && _sync is { Confirming: true } || _page is Page.HexValue or Page.HexGoTo or Page.HexSaveAs or Page.DiskUsageExportPath or Page.RegistryCreateForm or Page.RegistryDeleteValueReview or Page.RegistryDeleteKeyReview or Page.RegistryNewValueName or Page.RegistryNewValueData or Page.RegistryEditValueData or Page.RegistryRenameValueName or Page.RegistryRenameKeyName ||
        _page == Page.LinkReview && _link is { Items.Length: 1 };

    internal void OnKey(KeyChord key, string? text)
    {
        // As the host delivered it, made into the key FileCat means (H-14); Key capture shows what arrived.
        if (VisiblePage != Page.KeyCapture) key = FromHost(key, ref text);
        // Without the kitty keyboard protocol, Ctrl+Backspace is the byte a Backspace key set to send ^H sends: it acts as
        // Backspace wherever Backspace acts (H-14).
        if (!TerminalInput.KittyKeyboard && key == new KeyChord("Back", KeyMods.Ctrl)) key = new KeyChord("Back", KeyMods.None);
        // Every key is input: a server question shows at once only if none arrived since the call it belongs to began (H-18).
        // Answering a server question is part of the call that waits on it, so its keys do not count.
        if (VisiblePage != Page.RemotePrompt) _inputSerial++;
        _pendingRemoteWait = null;
        var before = VisiblePage;
        _keyDepth++;
        try { OnKeyCore(key, text); }
        finally
        {
            _keyDepth--;
            BindRemoteWait();
            FlushDeferredRefreshes();
            // A key that returns to the panels ends a message an earlier key set on another page (M-31, L-29).
            if (before != Page.Panels && VisiblePage == Page.Panels && _statusByKey && _statusSerial != _inputSerial)
                _status = "";
        }
    }

    private void OnKeyCore(KeyChord key, string? text)
    {
        if (_disposed) return;
        if (_elevatedReadOnly)
        {
            ElevatedReadOnlyKey(key, text);
            Changed?.Invoke();
            return;
        }
        // Any key replaces a review that waits for its listing.
        _openWhenListed = null;
        // Key capture and the theme picker take keys before vi keys and letter case change them. While the terminal is too
        // small they wait behind the resize notice as other pages do (M-46): only Esc, F10 and Ctrl+Q reach them, so a key
        // the person cannot see never saves a theme.
        if (VisiblePage is Page.KeyCapture or Page.ThemePicker)
        {
            if (CanAccept || key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("F10", KeyMods.None) ||
                key == new KeyChord("Q", KeyMods.Ctrl))
            {
                if (VisiblePage == Page.KeyCapture) KeyCaptureKey(key, text);
                else ThemePickerKey(key);
            }
            Changed?.Invoke();
            return;
        }
        // Vi keys and the key file's movement chords (M-47), before letters lose their case: on a page that takes no typed
        // text a movement becomes the key the page already handles (j Down, gg Home, Ctrl+D half a page of Down), and vi's
        // own keys (/ n N q :) act where vi mode puts them. A page that takes typed text gets its letters as text.
        int repeat = 1;
        if ((_viKeys || _moves.Any) && TakeViKey(ref key, ref text, out repeat))
        {
            Changed?.Invoke();
            return;
        }
        // A capital arrives as Shift and the letter, from Shift or Caps Lock alike: where letters are commands they mean
        // the same in either case (L-31).
        if (key.Mods == KeyMods.Shift && key.Key.Length == 1 && char.IsAsciiLetterUpper(key.Key[0]) && LettersIgnoreCase(VisiblePage))
            key = new KeyChord(key.Key, KeyMods.None);
        // While the terminal is too small the page is hidden behind the resize notice: only Esc and F10 act on it, so no
        // key can move focus, fill a field or open a review that the person cannot see. Down to 40 x 12 the panels browse,
        // and the viewer, Help and Quit show and take their own keys (M-46).
        bool compactKey = Compact && CompactPage(VisiblePage) && (VisiblePage != Page.Panels || CompactPanelKey(key, text));
        if (!CanAccept && !compactKey && key != new KeyChord("Escape", KeyMods.None) && key != new KeyChord("F10", KeyMods.None) &&
            key != new KeyChord("Q", KeyMods.Ctrl))
        {
            if (Compact && VisiblePage == Page.Panels)
            {
                // As this host shows keys: where it keeps F1, ? is Help's key (H-14).
                _status = HostText("That key needs at least 60 x 18; here the arrows, Enter, Backspace, Tab and F3 act, and F1 or ? opens Help.");
                Changed?.Invoke();
                return;
            }
            // A submitting key dropped here makes the page ask first once the terminal is large enough again (C-01).
            if (!IsOverlay(VisiblePage) && IsSubmittingKey(VisiblePage, key)) _entries[^1].SubmitDuringWait = true;
            _sizeBlockedApproval = true;
            Changed?.Invoke();
            return;
        }
        if (VisiblePage == Page.RemotePrompt)
        {
            // F10 quits at once; Ctrl+Q, which also resumes a terminal stopped with Ctrl+S, only when pressed twice, as on
            // every other page (M-62): one press used to reject the host key or the password.
            if (key == new KeyChord("F10", KeyMods.None) || key == new KeyChord("Q", KeyMods.Ctrl) && CtrlQConfirmed())
            { FinishRemoteQuestion(null); OpenQuit(); }
            else if (key != new KeyChord("Q", KeyMods.Ctrl)) RemotePromptKey(key, text);
            Changed?.Invoke();
            return;
        }
        if (VisiblePage is Page.Panels or Page.Operations && key == new KeyChord("Z", KeyMods.None))
        {
            if (UnixTerminalJobControl.CanSuspend()) SuspendRequested?.Invoke();
            else _status = OperatingSystem.IsWindows() ? "Suspend is a Unix job-control feature; it is not available on Windows."
                : "Suspend needs a shell with job control; Ctrl+O opens a shell instead.";
            Changed?.Invoke();
            return;
        }
        if (key == new KeyChord("Q", KeyMods.Ctrl))
        {
            if (CtrlQConfirmed()) OpenQuit();
            else Changed?.Invoke();
            return;
        }
        if (key == new KeyChord("F10", KeyMods.None))
        {
            OpenQuit();
            return;
        }
        if (key == new KeyChord("R", KeyMods.Ctrl))
        {
            RepaintRequested?.Invoke();
            if (VisiblePage == Page.Panels)
            {
                if (Active.Location is { } reread) AwaitServer(reread, ListingRuns(Active));
                Active.Refresh();
                _status = "Repainted the screen and reread the active folder.";
            }
            Changed?.Invoke();
            return;
        }
        // ? opens Help on the panels and the lists, for terminals and keyboards without F1 (H-14).
        if (_keymap.Resolve(key, CommandContext.Global) == CommandIds.Help ||
            text == "?" && key.Mods is KeyMods.None or KeyMods.Shift && QuestionMarkOpensHelp(VisiblePage))
        {
            if (VisiblePage is Page.ArchiveOpening or Page.ArchivePassword or Page.ArchiveRecovery || _archiveRecoveryBusy)
            {
                if (VisiblePage == Page.ArchivePassword) _archiveSecretProblem = "Enter to unlock, or Esc to leave this archive.";
                else if (VisiblePage == Page.ArchiveRecovery || _archiveRecoveryBusy) _archiveRecoveryMessage = "Finish or leave the archive recovery review before opening Help.";
                else _status = "Finish or cancel opening this archive before opening Help.";
                Changed?.Invoke(); return;
            }
            // Help is an overlay (H-07): what loads under it (a capture, a review's checks) goes on loading, and its
            // result is shown when Help closes.
            if (VisiblePage == Page.Help) CloseHelp();
            else ShowHelpOverlay();
            Changed?.Invoke();
            return;
        }
        // F12, or Ctrl+J (which a terminal without the kitty protocol delivers as Ctrl+Enter), opens Operations over any
        // page as an overlay, so Esc returns to the page as it was (H-07, H-18).
        if ((key == new KeyChord("F12", KeyMods.None) || key == new KeyChord("J", KeyMods.Ctrl) ||
             key == new KeyChord("Enter", KeyMods.Ctrl)) && OperationsOverlayAllowed())
        {
            OpenOperations();
            Changed?.Invoke();
            return;
        }
        // The edit pages take F12 themselves: they close first, or wait while they save a copy or discard (H-18). Ctrl+J and
        // Ctrl+Enter, F12 for a keyboard without F-keys, reach them as F12 does (core review round 2, #3).
        if ((key == new KeyChord("J", KeyMods.Ctrl) || key == new KeyChord("Enter", KeyMods.Ctrl)) &&
            VisiblePage is Page.RemoteEdit or Page.ArchiveEdit)
        {
            // Through the page's guard, as F12 itself goes: a raw key, not the Actions menu's deliberate choice, so the 250 ms
            // guard stays (review round 3, L9).
            var f12 = new KeyChord("F12", KeyMods.None);
            NoteReadiness();
            if (!GuardSubmittingKey(f12)) DispatchPageKey(f12, null);
            Changed?.Invoke();
            return;
        }
        // Ctrl+G lists a review page's F-key actions, for terminals without F-keys or Alt (H-14).
        if (key == new KeyChord("G", KeyMods.Ctrl) && !IsOverlay(VisiblePage) && PageActions(VisiblePage) is { } pageActions)
        {
            OpenPageActions(pageActions);
            Changed?.Invoke();
            return;
        }
        // A submitting key that may be a repeat, or meant for another page, asks first (C-01).
        NoteReadiness();
        if (!GuardSubmittingKey(key))
        {
            // Half a page is the line key pressed as many times as half the page's rows, while that page is shown.
            var shown = _entries[^1];
            Page shownPage = shown.Page;
            DispatchPageKey(key, text);
            for (int i = 1; i < repeat && ReferenceEquals(_entries[^1], shown) && shown.Page == shownPage; i++)
                DispatchPageKey(key, text);
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Pages whose letters are commands and that take no typed text (L-31): there a letter means the same in either case.
    /// They ignored every key with a modifier, so Shift or Caps Lock silenced them. The viewer, vi-style keys and typed
    /// fields keep their case.
    /// </summary>
    private bool LettersIgnoreCase(Page page) => page switch
    {
        // Help is not here: its n and N keep their case (M-49), and HelpKey takes K in either case itself.
        Page.Panels or Page.Operations or Page.OperationDetail or Page.Interrupted or Page.Quit or
            Page.Properties or Page.DiskUsage or Page.PosixAclInspect or Page.PermissionInspect or Page.DarwinAclInspect or
            Page.Hotlist => true,
        Page.Decision => !_decisionAsking,
        Page.OpenerReview => true,
        Page.CommandLine => _command?.Prepared is not null,
        _ => SubmitsWithLetter(page),
    };

    /// <summary>The page shown takes the key: its own key handler, with its own checks.</summary>
    private void DispatchPageKey(KeyChord key, string? text)
    {
        switch (VisiblePage)
        {
            case Page.Panels: PanelKey(key, text); break;
            case Page.CommandLine: CommandLineKey(key, text); break;
            case Page.OpenerReview: OpenerReviewKey(key); break;
            case Page.Properties: PropertiesKey(key); break;
            case Page.HiddenData: HiddenDataKey(key); break;
            case Page.PermissionInspect: WindowsPermissionInspectKey(key); break;
            case Page.PermissionGrantForm: WindowsGrantFormKey(key, text); break;
            case Page.PermissionGrantReview: WindowsGrantReviewKey(key); break;
            case Page.PosixAclInspect: LinuxAclInspectKey(key); break;
            case Page.DarwinAclInspect: DarwinAclInspectKey(key); break;
            case Page.PosixAclGrantForm: LinuxAclGrantFormKey(key, text); break;
            case Page.PosixAclGrantReview: LinuxAclGrantReviewKey(key); break;
            case Page.PermissionModeEdit: PermissionModeEditKey(key, text); break;
            case Page.PermissionModeReview: PermissionModeReviewKey(key); break;
            case Page.RegistryEvidence: RegistryEvidenceKey(key); break;
            case Page.RegistryCreateForm: RegistryCreateFormKey(key, text); break;
            case Page.RegistryCreateReview: RegistryCreateReviewKey(key); break;
            case Page.RegistryDeleteValueReview: RegistryDeleteValueKey(key, text); break;
            case Page.RegistryDeleteKeyReview: RegistryDeleteKeyKey(key, text); break;
            case Page.RegistryNewValueName: RegistryNewValueNameKey(key, text); break;
            case Page.RegistryNewValueData: RegistryNewValueDataKey(key, text); break;
            case Page.RegistryNewValueReview: RegistryNewValueReviewKey(key); break;
            case Page.RegistryEditValueData: RegistryEditValueDataKey(key, text); break;
            case Page.RegistryEditValueReview: RegistryEditValueReviewKey(key); break;
            case Page.RegistryRenameValueName: RegistryRenameValueNameKey(key, text); break;
            case Page.RegistryRenameValueReview: RegistryRenameValueReviewKey(key); break;
            case Page.RegistryRenameKeyName: RegistryRenameKeyNameKey(key, text); break;
            case Page.RegistryRenameKeyReview: RegistryRenameKeyReviewKey(key); break;
            case Page.RegistryCopyValueReview: RegistryCopyValueReviewKey(key); break;
            case Page.RegistryCopyKeyReview: RegistryCopyKeyReviewKey(key); break;
            case Page.Actions: ActionsKey(key, text); break;
            case Page.Hotlist: HotlistKey(key); break;
            case Page.Filter: FilterKey(key, text); break;
            case Page.MarkMask: MarkMaskKey(key, text); break;
            case Page.PanelFind: PanelFindKey(key, text); break;
            case Page.Location: LocationKey(key, text); break;
            case Page.Sort: SortKey(key); break;
            case Page.CreateItem: CreateItemKey(key, text); break;
            case Page.MtpCreateReview: MtpCreateReviewKey(key, text); break;
            case Page.MtpUploadReview: MtpUploadReviewKey(key); break;
            case Page.MtpRenameReview: MtpRenameReviewKey(key, text); break;
            case Page.MtpDeleteReview: MtpDeleteReviewKey(key, text); break;
            case Page.Capturing: if (key == new KeyChord("Escape", KeyMods.None)) CancelCapture(); break;
            case Page.Review: ReviewKey(key, text); break;
            case Page.Operations: OperationsKey(key); break;
            case Page.OperationDetail: OperationDetailKey(key); break;
            case Page.Decision: DecisionKey(key, text); break;
            case Page.Interrupted: InterruptedKey(key); break;
            case Page.CleanupConfirm: CleanupConfirmKey(key, text); break;
            case Page.ArchiveRecovery: ArchiveRecoveryKey(key, text); break;
            case Page.Viewer: ViewerKey(key, text); break;
            case Page.ViewerSearch: ViewerSearchKey(key, text); break;
            case Page.ViewerGoTo: ViewerGoToKey(key, text); break;
            case Page.RecoveryEvidence: RecoveryEvidenceKey(key); break;
            case Page.RecoverySearch: RecoverySearchKey(key); break;
            case Page.DeviceScanReview: DeviceScanReviewKey(key); break;
            case Page.HexEdit or Page.HexValue or Page.HexValueReview or Page.HexGoTo or Page.HexSaveReview or
                Page.HexSaveAs or Page.HexSaveAsReview or Page.HexSaving or Page.HexInterrupted or Page.HexExitReview: HexKey(key, text); break;
            case Page.HexRecoveryList or Page.HexRecoveryDetail or Page.HexRecoveryApplying: HexRecoveryKey(key, text); break;
            case Page.Help: HelpKey(key, text); break;
            case Page.Quit: QuitKey(key); break;
            case Page.DeleteReview: DeleteReviewKey(key, text); break;
            case Page.UndoReview: UndoReviewKey(key); break;
            case Page.SearchForm: SearchFormKey(key, text); break;
            case Page.SearchResults: SearchResultsKey(key); break;
            case Page.WorkingSets: WorkingSetsKey(key, text); break;
            case Page.Checksums: ChecksumsKey(key, text); break;
            case Page.CompareForm: CompareFormKey(key, text); break;
            case Page.Comparing: ComparingKey(key); break;
            case Page.FileDiff: FileDiffKey(key); break;
            case Page.BulkRename: BulkRenameKey(key, text); break;
            case Page.ExtractReview: ExtractReviewKey(key); break;
            case Page.PackReview: PackReviewKey(key, text); break;
            case Page.LinkReview: LinkReviewKey(key, text); break;
            case Page.SyncReview: SyncReviewKey(key, text); break;
            case Page.DiskUsage: DiskUsageKey(key); break;
            case Page.DiskUsageExportPath or Page.DiskUsageExportReview or Page.DiskUsageExporting: DiskUsageExportKey(key, text); break;
            case Page.ArchiveOpening: ArchiveOpeningKey(key); break;
            case Page.ArchivePassword: ArchivePasswordKey(key, text); break;
            case Page.ArchiveEdit: ArchiveEditKey(key, text); break;
            case Page.ArchiveFolder: ArchiveFolderKey(key, text); break;
            case Page.ArchiveDelete: ArchiveDeleteKey(key, text); break;
            case Page.ArchiveAdd: ArchiveAddKey(key, text); break;
            case Page.RemoteMutationReview: RemoteMutationKey(key, text); break;
            case Page.RemoteTransferReview: RemoteTransferKey(key, text); break;
            case Page.RemoteEdit: RemoteEditKey(key, text); break;
            case Page.RetainedEdits: RetainedEditsKey(key); break;
            case Page.FullNames: FullNamesKey(key); break;
        }
    }

    /// <summary>
    /// Whether F12 opens Operations over the page shown. Remote and archive edits close themselves first (their own F12);
    /// archive add defers it while it submits; a guarded write (a hex save, a hex recovery apply) ignores keys; the pages
    /// that refuse Help (opening an archive, its password, archive recovery) refuse it too.
    /// </summary>
    private bool OperationsOverlayAllowed()
    {
        switch (VisiblePage)
        {
            case Page.Operations or Page.RemoteEdit or Page.ArchiveEdit: return false;
            case Page.ArchiveAdd when _archiveAdd is { Stage: ArchiveAddStage.Submitting }: return false;
            case Page.HexSaving or Page.HexRecoveryApplying: return false;
            case Page.ArchiveOpening or Page.ArchivePassword or Page.ArchiveRecovery:
                _status = "Finish or leave this archive page before opening Operations.";
                return false;
        }
        if (_archiveRecoveryBusy) return false;
        return true;
    }

    /// <summary>A check that showed its "Checking" in the status was dropped: if it still shows, it says nothing was done.
    /// A superseded check says nothing; the later one's "Checking" shows.</summary>
    private void DroppedFromStatus(int generation, string checking)
    {
        if (_checkingShownBy != generation || _status != checking) return;
        if (generation == _pathCheck) StatusEvidence(TerminalText.Evidence(DroppedWords()));
        else _status = "";
    }

    /// <summary>The folder a panel shows, for tests.</summary>
    internal Location? PanelLocationForTests(int side) => _panels[side].Location;

    internal void OnPaste(string value)
    {
        if (_elevatedReadOnly) return;
        // A page first seen ready here (its check landed before any frame or key) clears a word typed before it: the paste
        // must not slip past that (C-01; review round 3, L10).
        NoteReadiness();
        if (VisiblePage != Page.RemotePrompt) _inputSerial++;
        // A first key of two (g of gg) waits for a key, not for a paste or a click (M-47).
        _movePending = null;
        _keyDepth++;
        try { OnPasteCore(value); }
        finally { _keyDepth--; FlushDeferredRefreshes(); }
    }

    private void OnPasteCore(string value)
    {
        if (!CanAccept && VisiblePage != Page.KeyCapture) return;
        if (VisiblePage == Page.KeyCapture)
        {
            RecordCapturedPaste(value);
            Changed?.Invoke();
            return;
        }
        if (VisiblePage == Page.RemotePrompt) { PasteRemotePrompt(value); return; }
        // Help, Quit, the Actions menu and Operations take no paste; the page under them keeps its field as it was.
        if (Covered) return;
        if (_page == Page.CommandLine) { PasteCommand(value); Changed?.Invoke(); return; }
        if (_page == Page.OpenerReview) return;
        if (_page is Page.HexValue or Page.HexGoTo or Page.HexSaveAs)
        {
            if (_field.PasteLine(value) is { } hexPasteProblem && _hex is { } hex) hex.Message = hexPasteProblem;
            Changed?.Invoke();
            return;
        }
        if (_page == Page.BulkRename)
        {
            BulkRenamePaste(value);
            Changed?.Invoke();
            return;
        }
        if (_page == Page.Checksums)
        {
            ChecksumsPaste(value);
            Changed?.Invoke();
            return;
        }
        if (_page == Page.SearchForm)
        {
            SearchPaste(value);
            Changed?.Invoke();
            return;
        }
        if (_page == Page.WorkingSets) { WorkingSetsPaste(value); Changed?.Invoke(); return; }
        if (_page == Page.ArchivePassword)
        {
            PasteArchivePassword(value);
            Changed?.Invoke();
            return;
        }
        if (_page == Page.ArchiveEdit) { PasteArchiveEdit(value); Changed?.Invoke(); return; }
        if (_page == Page.ArchiveFolder) { PasteArchiveFolder(value); Changed?.Invoke(); return; }
        if (_page == Page.ArchiveDelete) { PasteArchiveDelete(value); Changed?.Invoke(); return; }
        if (_page == Page.ArchiveAdd) { PasteArchiveAdd(value); Changed?.Invoke(); return; }
        if (_page == Page.RemoteEdit) { PasteRemoteEdit(value); return; }
        if (_page == Page.PackReview && _pack?.Details == true) return;
        // A refused or unbound object takes no paste, as it takes no keys (the twentieth review: a paste cleared the reason).
        if (_page == Page.PermissionModeEdit && (_permissionBusy || _permissionReview is not { Refusal: null })) return;
        if (_page == Page.PermissionGrantForm && _windowsGrantBusy) return;
        if (_page == Page.PosixAclGrantForm && _linuxAclBusy) return;
        if (_page == Page.RegistryDeleteValueReview && _registryDeleteBusy) return;
        if (_page == Page.RegistryDeleteKeyReview && (_registryDeleteKeyBusy || _registryDeleteKeyEvidence is null)) return;
        if (_page == Page.RegistryEditValueData && (_registryEditBusy || _registryEditPrevious is null)) return;
        if (_page == Page.RegistryRenameValueName && (_registryRenameBusy || _registryRenameSnapshot is null)) return;
        if (_page == Page.RegistryRenameKeyName && (_registryKeyRenameBusy || _registryKeyRenameEvidence is null)) return;
        // Pasted text on the panels stays inert (M-57): it says which key pastes FileCat's file buffer and which takes a path.
        if (_page == Page.Panels)
        {
            _status = "Pasted text does nothing on the panels: B pastes FileCat's file buffer; Ctrl+L takes a path.";
            Changed?.Invoke();
            return;
        }
        // A copied line often brings its line ending; a one-line prompt takes the text without it. Each prompt's limit is
        // set when it opens; a paste of several lines, or one that would pass the limit, is refused whole and says so.
        if (!IsEditing) return;
        string before = _field.Text;
        if (_field.PasteLine(value) is { } problem)
        {
            if (_page == Page.CreateItem) _createProblem = problem;
            else if (_page == Page.MtpCreateReview) _mtpCreateProblem = problem;
            else if (_page == Page.MtpRenameReview && _mtpRename is { } rename) rename.Problem = problem;
            else if (_page == Page.MtpDeleteReview && _mtpDelete is { } mtpDelete) mtpDelete.Problem = problem;
            else if (_page == Page.PermissionModeEdit) _permissionProblem = problem;
            else if (_page == Page.SyncReview && _sync is { } syncReview) syncReview.Problem = problem;
            else if (_page == Page.PermissionGrantForm) _windowsGrantProblem = problem;
            else if (_page == Page.PosixAclGrantForm) _linuxAclProblem = problem;
            else if (_page == Page.RegistryCreateForm) _registryCreateProblem = problem;
            else if (_page == Page.RegistryDeleteValueReview) _registryDeleteProblem = problem;
            else if (_page == Page.RegistryDeleteKeyReview) _registryDeleteKeyProblem = problem;
            else if (_page is Page.RegistryNewValueName or Page.RegistryNewValueData) _registryNewProblem = problem;
            else if (_page == Page.RegistryEditValueData) _registryEditProblem = problem;
            else if (_page == Page.RegistryRenameValueName) _registryRenameProblem = problem;
            else if (_page == Page.RegistryRenameKeyName) _registryKeyRenameProblem = problem;
            else _status = problem;
        }
        else if (_field.Text != before)
        {
            if (_page == Page.Review) { _suggested = false; Prepare(); }
            if (_page == Page.PanelFind) JumpToTyped();
            if (_page == Page.RemoteMutationReview) _remoteMutationProblem = null;
            if (_page == Page.PackReview) ProbePack();
            if (_page == Page.LinkReview && _link is { } pastedLink) RecomputeLinkPreview(pastedLink);
            if (_page == Page.CreateItem) _createProblem = null;
            if (_page == Page.MtpCreateReview) _mtpCreateProblem = null;
            if (_page == Page.MtpRenameReview && _mtpRename is { } rename) rename.Problem = null;
            if (_page == Page.MtpDeleteReview && _mtpDelete is { } mtpDelete) mtpDelete.Problem = null;
            if (_page == Page.PermissionModeEdit) _permissionProblem = null;
            if (_page == Page.SyncReview && _sync is { } pastedSync) pastedSync.Problem = null;
            if (_page == Page.PermissionGrantForm) _windowsGrantProblem = null;
            if (_page == Page.PosixAclGrantForm) _linuxAclProblem = null;
            if (_page == Page.RegistryCreateForm) _registryCreateProblem = null;
            if (_page == Page.RegistryDeleteValueReview) _registryDeleteProblem = null;
            if (_page == Page.RegistryDeleteKeyReview) _registryDeleteKeyProblem = null;
            if (_page is Page.RegistryNewValueName or Page.RegistryNewValueData) _registryNewProblem = null;
            if (_page == Page.RegistryEditValueData) _registryEditProblem = null;
            if (_page == Page.RegistryRenameValueName) _registryRenameProblem = null;
            if (_page == Page.RegistryRenameKeyName) _registryKeyRenameProblem = null;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Mouse input can navigate a rendered listing, never approve a review or decision. A click is input as a key is: it
    /// ends a message an earlier key set (L-29), and a server question raised after it waits (H-18).
    /// </summary>
    internal bool OnMouse(int x, int y, TerminalMouseAction action)
    {
        if (_elevatedReadOnly) return false;
        if (VisiblePage != Page.RemotePrompt) _inputSerial++;
        _pendingRemoteWait = null;
        _movePending = null;
        _keyDepth++;
        try { return OnMouseCore(x, y, action); }
        finally
        {
            _keyDepth--;
            BindRemoteWait();
            FlushDeferredRefreshes();
        }
    }

    /// <summary>
    /// The rows of the list page last drawn that a click chooses (L-66), each with what a double click does there; filled as
    /// list pages draw, for the page in <see cref="_clickPage"/>. Approvals register none: they stay keyboard-only.
    /// </summary>
    private readonly Dictionary<int, (Action Choose, Action? Open)> _clickRows = [];
    private Page? _clickPage;

    /// <summary>A list row a click chooses, and a double click opens (L-66).</summary>
    private void ClickRow(int y, Action choose, Action? open = null) => _clickRows[y] = (choose, open);

    /// <summary>
    /// Pages whose Up and Down only move through a list or scroll (L-66): the wheel moves three rows there. Prompts and
    /// reviews are not among them, where Up and Down recall history or move between fields, and approvals stay keyboard-only.
    /// </summary>
    private bool WheelScrolls(Page page) => page switch
    {
        Page.Help => !_helpSearching,
        Page.Operations or Page.OperationDetail or Page.SearchResults or Page.DiskUsage or Page.Hotlist or Page.RetainedEdits or
            Page.Actions or Page.FileDiff or Page.FullNames => true,
        Page.WorkingSets => _workingSetMode is not (WorkingSetMode.Name or WorkingSetMode.Delete),
        _ => false,
    };

    /// <summary>
    /// The wheel and clicks beyond the panels (L-66): on a list page the wheel moves three rows and a click chooses a row,
    /// a double click opening it as Enter does there; on any other page, reviews and approvals among them, they do nothing.
    /// </summary>
    private bool PageMouse(int y, TerminalMouseAction action)
    {
        var page = VisiblePage;
        if (action is TerminalMouseAction.WheelUp or TerminalMouseAction.WheelDown)
        {
            if (!WheelScrolls(page)) return false;
            var step = new KeyChord(action == TerminalMouseAction.WheelUp ? "Up" : "Down", KeyMods.None);
            for (int i = 0; i < 3 && VisiblePage == page; i++) DispatchPageKey(step, null);
            Changed?.Invoke();
            return true;
        }
        if (action is not (TerminalMouseAction.Focus or TerminalMouseAction.Open) || _clickPage != page ||
            !_clickRows.TryGetValue(y, out var row))
            return false;
        row.Choose();
        if (action == TerminalMouseAction.Open) row.Open?.Invoke();
        Changed?.Invoke();
        return true;
    }

    private bool OnMouseCore(int x, int y, TerminalMouseAction action)
    {
        // Lists beyond the panels and the viewer take the wheel and clicks too (L-66).
        if (!_disposed && CanAccept && VisiblePage is not (Page.Panels or Page.Viewer)) return PageMouse(y, action);
        // The wheel scrolls a viewer three lines at a time.
        if (!_disposed && VisiblePage == Page.Viewer && (CanAccept || Compact) && _viewer is { } viewer &&
            action is TerminalMouseAction.WheelUp or TerminalMouseAction.WheelDown)
        {
            for (int i = 0; i < 3; i++)
                if (action == TerminalMouseAction.WheelUp) viewer.LineUp(_width); else viewer.LineDown(_width);
            EnsureViewerLine();
            Changed?.Invoke();
            return true;
        }
        // A compact terminal's single panel takes clicks and the wheel too (M-46).
        if (_disposed || VisiblePage != Page.Panels || !CanAccept && !Compact || y < 3 || y >= 3 + PanelHeight)
            return false;
        int panel;
        if (_width >= 80 && _height >= 24)
        {
            int panelWidth = (_width - 2) / 2;
            panel = x < panelWidth ? 0 : x > panelWidth && x < 2 * panelWidth + 1 ? 1 : -1;
        }
        else panel = x >= 0 && x < _width ? _active : -1;
        if (panel < 0 || x < 0) return false;
        // The quick view in the TARGET panel's place takes no click (L-68).
        if (_quickView && panel != _active && _width >= 80 && _height >= 24) return false;
        // A click or the wheel on a panel ends the message, as the arrows do (L-29).
        _status = "";
        var listing = _panels[panel];
        if (action is TerminalMouseAction.WheelUp or TerminalMouseAction.WheelDown)
        {
            int rows = EntryRows(listing);
            int top = Math.Clamp(_top[panel], 0, Math.Max(0, listing.VisibleCount - rows));
            int next = Math.Clamp(top + (action == TerminalMouseAction.WheelDown ? 3 : -3),
                0, Math.Max(0, listing.VisibleCount - rows));
            if (next != top)
            {
                _top[panel] = next;
                if (listing.FocusedIndex < next) listing.SetFocus(next);
                else if (listing.FocusedIndex >= next + rows)
                    listing.SetFocus(next + rows - 1);
                Changed?.Invoke();
            }
            return true;
        }
        int index = _top[panel] + y - 3;
        // A click on a notice row below the entries is not a click on an entry.
        if (y - 3 >= EntryRows(listing) || index >= listing.VisibleCount) return false;
        ActivatePanel(panel);
        listing.SetFocus(index);
        if (action == TerminalMouseAction.ToggleMark) listing.ToggleMark(index);
        else if (action == TerminalMouseAction.Open) PanelKey(new KeyChord("Enter", KeyMods.None), null);
        Changed?.Invoke();
        return true;
    }

    private long _ctrlQAt;

    /// <summary>Ctrl+Q was pressed once and a second press within three seconds quits.</summary>
    private bool QuitPending => _ctrlQAt != 0 && Environment.TickCount64 - _ctrlQAt <= 3000;

    /// <summary>
    /// Ctrl+Q also resumes a terminal stopped with Ctrl+S, so it quits only when pressed twice within three seconds; F10
    /// quits at once. The first press is answered on the key row of whatever page is open, for the three seconds it waits.
    /// </summary>
    private bool CtrlQConfirmed()
    {
        long now = Environment.TickCount64;
        if (now - _ctrlQAt > 3000)
        {
            _ctrlQAt = now;
            return false;
        }
        _ctrlQAt = 0;
        return true;
    }

    private void PanelKey(KeyChord key, string? text)
    {
        // Moving the focus ends a message, so the focused item's line (size, time, mode, owner, link target) shows; any
        // other key ends a message an earlier key set (L-29).
        if (_statusSerial != _inputSerial ||
            key.Mods == KeyMods.None && key.Key is "Up" or "Down" or "PageUp" or "PageDown" or "Home" or "End" or "Tab")
            _status = "";
        if (_panelFindStop is not null &&
            (key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("C", KeyMods.Ctrl)))
        { CancelPanelFind(); _status = "Find canceled."; return; }
        if (key.Mods == KeyMods.None && key.Key == "S")
        {
            CancelPanelFind();
            _field.Set("", 256);
            _page = Page.PanelFind;
            _panelFindListing = Active;
            _panelFindOrigin = (Active.TryGetFocused(out var origin) && origin.Kind != EntryKind.Parent ? origin.Name : null,
                Active.FocusedIndex);
            _panelFindProblem = null;
            return;
        }
        if (key == new KeyChord("L", KeyMods.Ctrl))
        {
            CancelPanelFind();
            _field.Set(Active.Location is { Scheme: Schemes.Registry } registry ? "reg:" + registry.Path :
                Active.Location is { Scheme: Schemes.Mtp } ? "mtp:" : DisplayPath(Active));
            _page = Page.Location;
            return;
        }
        // ~ goes home, as in the desktop app (the shared Go to home folder command) and nnn; like Ctrl+L it also leaves a
        // Registry or device panel.
        if (_keymap.Resolve(key, CommandContext.Panel) == CommandIds.Home || TerminalInput.Produces(key, text, "~"))
        { GoHome(); return; }
        if (Active.Location is { Scheme: Schemes.Registry } && RefuseRegistryPanelCommand(key, text)) return;
        if (Active.Location is { Scheme: Schemes.Mtp } && RefuseMtpPanelCommand(key, text)) return;
        if (key == new KeyChord("O", KeyMods.None)) { _page = Page.Sort; return; }
        if (key == new KeyChord("T", KeyMods.None))
        {
            if (IsRemote(Active)) _status = "This server does not create an empty file directly; make it locally, then copy it.";
            else OpenCreateItem(JobKind.CreateFile);
            return;
        }
        // Plain-key commands match the character typed, with Shift or AltGr as the layout needs (H-15).
        if (TerminalInput.Produces(key, text, ";")) { OpenCommandLine(); return; }
        if (TerminalInput.Produces(key, text, "!")) { OpenCommandLine(oneShot: true); return; }
        if (TerminalInput.IsTypedText(key, text) && text is "," or ".")
        { StepTab(text == "." ? 1 : -1); return; }
        if (TerminalInput.IsTypedText(key, text) && text is "[" or "]")
        { StepHistory(forward: text == "]"); return; }
        if (key.Mods == KeyMods.None && key.Key is "N" or "P")
        { StartPanelFind(key.Key == "N"); return; }
        if (key == new KeyChord("O", KeyMods.Ctrl)) { OpenShell(); return; }
        if (key == new KeyChord("X", KeyMods.None)) { OpenHexEditor(); return; }
        if (key == new KeyChord("Y", KeyMods.None)) { OpenHexRecovery(); return; }
        if (key == new KeyChord("R", KeyMods.None)) { OpenRecoveryImage(); return; }
        if (Active.Location is { Scheme: Schemes.Recovery } && key == new KeyChord("G", KeyMods.None)) { OpenRecoverySearch(); return; }
        // Esc stops a deeper search G started; what the scan found before stays listed.
        if (key == new KeyChord("Escape", KeyMods.None) && ReferenceEquals(_recoverySearchListing, Active) &&
            (Active.State == ListingState.Loading || Active.IsRefreshing))
        {
            _recoverySearchListing = null;
            _recoverySearchRun = null;
            Active.CancelLoading();
            _status = "Search stopped; what the scan found before stays listed.";
            return;
        }
        // Esc stops counting folder sizes; the sizes counted so far stay (M-34).
        if (key == new KeyChord("Escape", KeyMods.None) && _sizing is not null)
        { StopFolderSizes("Counting stopped; the sizes counted so far stay."); return; }
        // Esc closes the quick view (L-68), giving the TARGET panel its listing back.
        if (key == new KeyChord("Escape", KeyMods.None) && _quickView) { ToggleQuickView(); return; }
        string? command = _keymap.Resolve(key, CommandContext.Panel);
        // Q shows the focused item in the TARGET panel's place (L-68), or the shared Quick view command where its chord
        // arrives; its desktop chord, Ctrl+Q, quits here.
        if (command == CommandIds.QuickView || key == new KeyChord("Q", KeyMods.None)) { ToggleQuickView(); return; }
        // Alt+F6, FAR's key, or the shared Create link command: a reviewed link to the focused or marked items (L-68).
        if (command == CommandIds.CreateLink || key == new KeyChord("F6", KeyMods.Alt)) { OpenLinkReview(); return; }
        // Ctrl+Space counts the focused or marked folders' sizes (M-34, mc's key); Alt+T cycles the listing (M-33).
        if (command == CommandIds.CountFolderSizes || key == new KeyChord("Space", KeyMods.Ctrl)) { CountFolderSizes(); return; }
        if (key == new KeyChord("T", KeyMods.Alt)) { CycleListingMode(); return; }
        // The hotlist (I-07): ' as ranger's jump key, or the shared Bookmarks command where its chord (Ctrl+D) arrives.
        if (command == CommandIds.Bookmarks || TerminalInput.Produces(key, text, "'")) { OpenHotlist(); return; }
        // Hidden files (I-07): Alt+. as in mc, or the shared command where the kitty protocol delivers Ctrl+. or Ctrl+H.
        if (command == CommandIds.ToggleHidden || key == new KeyChord(".", KeyMods.Alt)) { ToggleHidden(); return; }
        if (Target.Location is { Scheme: Schemes.Registry } && command is CommandIds.Copy or CommandIds.Move)
        { _status = "The Registry panel cannot receive file transfers; use a Registry command in that panel."; return; }
        if (Target.Location is { Scheme: Schemes.Mtp } && command == CommandIds.Copy)
        { OpenMtpUploadReview(); return; }
        if (Target.Location is { Scheme: Schemes.Mtp } && command == CommandIds.Move)
        { _status = "TARGET device unchanged: F6 move needs a separate reviewed device route; use F5 to copy files."; return; }
        if (Active.Location is { Scheme: Schemes.Recovery } && command is
            CommandIds.Edit or CommandIds.Move or CommandIds.Delete or CommandIds.DeletePermanent or
            CommandIds.Rename or CommandIds.Duplicate or CommandIds.MakeDirectory or CommandIds.Pack or
            CommandIds.BulkRename)
        { _status = "Deleted-item recovery reads the image only. F3 views; F5 reviews a copy to TARGET."; return; }
        if (command == CommandIds.Edit) { OpenEditor(); return; }
        if (command == CommandIds.CopyToClipboard) { CaptureClipboard(JobKind.Copy); return; }
        if (command == CommandIds.CutToClipboard) { CaptureClipboard(JobKind.Move); return; }
        // Copy path and Copy name put text on the system clipboard (M-50); Ctrl+C fills FileCat's own file buffer.
        if (command == CommandIds.CopyPaths) { CopyFocused(path: true); return; }
        if (command == CommandIds.CopyNames) { CopyFocused(path: false); return; }
        // B pastes FileCat's file buffer (M-57): Windows Terminal turns Ctrl+V into a text paste, which the panels ignore.
        if (command == CommandIds.PasteFromClipboard || key == new KeyChord("B", KeyMods.None)) { OpenClipboardPaste(); return; }
        // Vi's : opens it too (M-47), and its filter then reads as a : line.
        if (command == CommandIds.ContextMenu || key == new KeyChord("C", KeyMods.None)) { OpenActions(colon: text == ":"); return; }
        // Legacy SSH and tmux input often splits Alt+Enter into Escape, Enter. A is the reliable plain-key route.
        if (command == CommandIds.Properties || key == new KeyChord("A", KeyMods.None)) { OpenProperties(); return; }
        if (key == new KeyChord("E", KeyMods.None) || command == CommandIds.EditSessions)
        { OpenRetainedEdits(); return; }
        if (command == CommandIds.Undo) { OpenUndo(null); return; }
        if (command == CommandIds.OpenTerminal) { OpenShell(); return; }
        if (command == CommandIds.FindFiles || key == new KeyChord("F", KeyMods.None)) { OpenSearchForm(); return; }
        if (command == CommandIds.WorkingSets || key == new KeyChord("W", KeyMods.None)) { OpenWorkingSets(); return; }
        // Alt+W survives legacy SSH and tmux key protocols that cannot distinguish Ctrl+Shift+W from Ctrl+W.
        if (command == CommandIds.AddToWorkingSet || key == new KeyChord("W", KeyMods.Alt))
        { OpenWorkingSets(addSelection: true); return; }
        if (command == CommandIds.CompareDirectories || TerminalInput.Produces(key, text, "=")) { OpenCompareForm(); return; }
        // Ctrl+I shares the Tab byte in legacy terminal protocols; I is the reliable SSH/tmux gesture.
        if (command == CommandIds.CompareFiles || key == new KeyChord("I", KeyMods.None)) { OpenFileDiff(); return; }
        if (command == CommandIds.BulkRename || key == new KeyChord("M", KeyMods.None)) { OpenBulkRename(); return; }
        if (command == CommandIds.Checksum || key == new KeyChord("H", KeyMods.None)) { OpenChecksums(); return; }
        if (command == CommandIds.VerifyChecksums || key == new KeyChord("V", KeyMods.None)) { VerifyFocusedManifest(); return; }
        if (command == CommandIds.DiskSpace || key == new KeyChord("D", KeyMods.None)) { OpenDiskUsage(); return; }
        if (command == CommandIds.Copy)
        {
            OpenReview();
            return;
        }
        if (command == CommandIds.Move) { OpenReview(kind: JobKind.Move); return; }
        if (command == CommandIds.Pack) { OpenPackReview(); return; }
        if (command == CommandIds.Delete)
        {
            if (ResultSetProvider.IsResultSet(Active.Location)) RemoveResultPanelReferences();
            else if (IsRemote(Active)) OpenRemoteMutation(RemoteMutationKind.Delete);
            else if (InArchive(Active)) OpenArchiveDelete();
            else OpenDeleteReview(permanent: false);
            return;
        }
        if (command == CommandIds.DeletePermanent)
        {
            if (ResultSetProvider.IsResultSet(Active.Location))
                _status = "Shift+F8 does not delete originals from a result set. F8 removes references only.";
            else if (IsRemote(Active)) OpenRemoteMutation(RemoteMutationKind.Delete);
            else if (InArchive(Active)) OpenArchiveDelete();
            else OpenDeleteReview(permanent: true);
            return;
        }
        if (command == CommandIds.Rename)
        {
            if (IsRemote(Active)) OpenRemoteMutation(RemoteMutationKind.Rename);
            else OpenRenameReview();
            return;
        }
        if (command == CommandIds.Duplicate) { OpenDuplicateReview(); return; }
        if (command == CommandIds.NewTab) { OpenNewTab(); return; }
        if (command == CommandIds.CloseTab) { CloseActiveTab(); return; }
        if (command == CommandIds.NextTab) { StepTab(1); return; }
        if (command == CommandIds.PreviousTab) { StepTab(-1); return; }
        if (command == CommandIds.OpenInNewTab) { OpenFocusedInNewTab(); return; }
        if (command == CommandIds.MakeDirectory)
        {
            if (IsRemote(Active)) OpenRemoteMutation(RemoteMutationKind.CreateDirectory);
            else OpenCreateItem(JobKind.CreateDirectory);
            return;
        }
        if (command is CommandIds.View or CommandIds.ViewAlternate)
        {
            OpenViewer(command == CommandIds.ViewAlternate);
            return;
        }
        SortField? sort = command switch
        {
            CommandIds.SortName => SortField.Name,
            CommandIds.SortExtension => SortField.Extension,
            CommandIds.SortTime => SortField.Modified,
            CommandIds.SortSize => SortField.Size,
            CommandIds.SortNone => SortField.None,
            _ => null,
        };
        if (sort is { } field)
        {
            ApplySort(field);
            return;
        }
        if (command == CommandIds.MarkAll) { Active.MarkAll(true); return; }
        // Ctrl+Num- seldom survives a terminal; plain U unmarks everything too.
        if (command == CommandIds.MarkNone || key == new KeyChord("U", KeyMods.None))
        {
            int cleared = _panels[0].MarkedCount + _panels[1].MarkedCount;
            _panels[0].UnmarkEverything();
            _panels[1].UnmarkEverything();
            _status = cleared == 0 ? "Nothing was marked." : $"Unmarked {Many(cleared, "item")} in both panels.";
            return;
        }
        if (command == CommandIds.Back) { StepHistory(forward: false); return; }
        if (command == CommandIds.Forward) { StepHistory(forward: true); return; }
        if (command == CommandIds.Parent)
        {
            const string Top = "Already at the top of this location.";
            if (Active.Location is not { } location || Active.Provider?.GetParent(location) is not { } parent) _status = Top;
            // A local folder's, or an archive file's, refusal stats its path: read off the loop (review round 3, past pages #3's list).
            else if ((parent.IsFileSystem || InArchiveLocation(parent)) && OuterPath(parent) is { } outer)
                WhenPanelPathAllowed(outer, () => NavigateActive(parent, NameInParent(location)), Top);
            else if (LocationRefusal(parent) is null) NavigateActive(parent, NameInParent(location));
            else _status = Top;
            return;
        }
        if (key == new KeyChord("J", KeyMods.Ctrl) || key == new KeyChord("F12", KeyMods.None))
        {
            OpenOperations();
            return;
        }
        // Marking as the classic two-panel managers do: + marks and - unmarks the files a mask matches, * inverts the
        // marks of the files, Shift+Up/Down marks while moving (the third review: these only said "Nothing was marked").
        if (TerminalInput.IsTypedText(key, text) && text is "+" or "-")
        {
            _markMaskSelect = text == "+";
            _field.Set("*", 1024, 0, 1);
            _page = Page.MarkMask;
            return;
        }
        if (TerminalInput.Produces(key, text, "*"))
        {
            Active.InvertMarks(includeDirectories: false);
            _status = $"Inverted the marks of the files: {UiCount(Active.MarkedCount)} marked.";
            return;
        }
        if (key.Mods == KeyMods.Shift && key.Key is "Up" or "Down")
        {
            int at = Active.FocusedIndex;
            if (at >= 0) Active.ToggleMark(at);
            Active.SetFocus(at + (key.Key == "Down" ? 1 : -1));
            return;
        }
        if (key.Mods != KeyMods.None && !TerminalInput.Produces(key, text, "/")) return;
        if (text == "/")
        {
            OpenPanelFilter();
            return;
        }
        int focus = Active.FocusedIndex;
        switch (key.Key)
        {
            case "Tab":
                ActivatePanel(1 - _active);
                break;
            case "Up": Active.SetFocus(focus - 1); break;
            case "Down": Active.SetFocus(focus + 1); break;
            case "PageUp": Active.SetFocus(focus - EntryRows(Active)); break;
            case "PageDown": Active.SetFocus(focus + EntryRows(Active)); break;
            case "Home": Active.SetFocus(0); break;
            case "End": Active.SetFocus(Active.VisibleCount - 1); break;
            case "Space":
            case "Insert":
                // Marking moves on, so Ins Ins Ins marks three items in turn.
                if (focus >= 0)
                {
                    Active.ToggleMark(focus);
                    Active.SetFocus(focus + 1);
                }
                break;
            case "Enter":
                if (Active.TryGetFocused(out var linked) && linked.Has(EntryFlags.Link) &&
                    linked.Kind is EntryKind.File or EntryKind.Directory && Active.Location is { IsFileSystem: true } here &&
                    !InArchive(Active))
                {
                    FollowLink(here, linked);
                    break;
                }
                if (Active.TryGetFocused(out var entry) && (entry.IsContainer || entry.Has(EntryFlags.Container)) && !entry.Has(EntryFlags.Link) &&
                    Active.Provider is { } provider && Active.Location is { } location &&
                    (entry.Kind == EntryKind.Parent ? provider.GetParent(location) : provider.GetChildLocation(location, entry)) is { } child)
                {
                    // Leaving a disk image's top closes the tab its R opened, back in the tab and folder it came from.
                    if (entry.Kind == EntryKind.Parent && location.Scheme == Schemes.Recovery && child.IsFileSystem &&
                        CloseImageTab(NameInParent(location)))
                        break;
                    // The folder's, or the archive file's, refusal stats its path: read off the loop, as Backspace's is (review round 4, #7).
                    string? focusName = entry.Kind == EntryKind.Parent ? NameInParent(location) : null;
                    WhenLocationAllowed(child, PanelAsNow(), () => NavigateActive(child, focusName));
                }
                else if (Active.Location is { Scheme: Schemes.Recovery } && Active.TryGetFocused(out var recovered) &&
                         recovered.Kind == EntryKind.File)
                    OpenRecoveryEvidence(recovered);
                else if (Active.Location is { Scheme: Schemes.Registry } && Active.TryGetFocused(out var registryEntry) &&
                         registryEntry.Tag is RegistryRowInfo)
                    OpenRegistryEvidence(registryEntry);
                else if (Active.Location is { Scheme: Schemes.Mtp } && Active.TryGetFocused(out var deviceFile) &&
                         deviceFile.Kind == EntryKind.File)
                    _status = "F3 views this device file; F5 reviews a copy to a local TARGET folder.";
                else if (TryReviewOpener()) break;
                else if (Active.TryGetFocused(out var file) && file.Kind == EntryKind.File)
                    // A FIFO, socket or device is not a file F3 or F4 can open (the third review): say what it is instead.
                    _status = Active.Location is { Scheme: Schemes.Sftp } && file.Has(EntryFlags.Link)
                        ? "This server link is not followed automatically; inspect it on the server before opening."
                        : (FactsFor(Active, file)?.Type switch
                    {
                        'p' => "This is a FIFO (named pipe): FileCat does not open or read it.",
                        's' => "This is a socket: FileCat does not open or read it.",
                        'c' or 'b' => "This is a device: FileCat does not open or read it here.",
                        _ => "Enter opens folders, links and archives. F3 views this file and F4 edits it.",
                    });
                break;
        }
    }

    private void ActivatePanel(int panel)
    {
        if (panel == _active) return;
        CancelPanelFind();
        _status = "";
        _active = panel;
        WatchActivePanel();
        if (Active.State == ListingState.Complete) Active.Refresh();
        else _folderDirty = true;
    }

    private void SortKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _page = Page.Panels; return; }
        SortField? field = key.Key switch
        {
            "N" => SortField.Name, "E" => SortField.Extension, "T" => SortField.Modified,
            "S" => SortField.Size, "U" => SortField.None, _ => null,
        };
        if (key.Key == "R" && Active.Sort.Field != SortField.None)
        {
            ApplySort(Active.Sort.Field);
            _page = Page.Panels;
        }
        else if (field is { } selected)
        {
            ApplySort(selected);
            _page = Page.Panels;
        }
    }

    private void ApplySort(SortField field)
    {
        var current = Active.Sort;
        bool descending = field != SortField.None &&
            (current.Field == field ? !current.Descending : field is SortField.Modified or SortField.Size);
        Active.Sort = current with { Field = field, Descending = descending };
        // The same words as the column header ([time↓]), with the direction spelled out.
        string what = field switch
        {
            SortField.Extension => "extension", SortField.Modified => "time", SortField.Size => "size", _ => "name",
        };
        string order = field switch
        {
            SortField.Modified => descending ? "newest first" : "oldest first",
            SortField.Size => descending ? "largest first" : "smallest first",
            _ => descending ? "Z to A" : "A to Z",
        };
        _status = field == SortField.None ? "Using the provider's own order." : $"Sorted by {what}, {order}.";
    }

    private ListingModel NewListing(int side)
    {
        var listing = new ListingModel(_providers, _io, _owner, _paths.ListingScratch,
            listingMemoryBudgetBytes: _paths.ListingMemoryBudgetBytes ?? 96L * 1024 * 1024,
            indexBudget: _indexBudget);
        listing.Changed += (_, change) => PanelChanged(side, listing, change);
        // A new tab or panel listing shows hidden items as the others do (I-07).
        listing.ShowHidden = _showHidden;
        return listing;
    }

    private void OpenNewTab(Location? requested = null) => OpenNewTab(requested, pathChecked: false);

    private void OpenNewTab(Location? requested, bool pathChecked)
    {
        if (_tabs[_active].Count >= 8)
        { _status = "This panel supports at most eight open tabs."; return; }
        var location = requested ?? Active.Location;
        const string Refused = "The new tab needs an available local or remote folder.";
        if (location is null) { _status = Refused; return; }
        // A local folder's, or an archive file's, refusal and a folder's kind stat its path: read off the loop, and the tab
        // opens when they pass (review round 3, past pages #3's list).
        if (!pathChecked && (location.IsFileSystem || InArchiveLocation(location)) && OuterPath(location) is { } outer)
        {
            WhenPanelPathAllowed(outer, () => OpenNewTab(location, pathChecked: true), Refused, also: location.IsFileSystem
                ? () => TerminalLocalFacts.IsOrdinaryDirectory(location.Path) ? null : Refused
                : null);
            return;
        }
        // A disk image's refusal stats its path too (review round 4, #7).
        if (!pathChecked) { WhenLocationAllowed(location, PanelAsNow(), () => OpenNewTab(location, pathChecked: true), Refused); return; }
        var listing = NewListing(_active);
        try { listing.Load(location); }
        catch { listing.Dispose(); throw; }
        int index = _tabIndex[_active] + 1;
        _tabs[_active].Insert(index, new PanelTab(listing));
        ActivateTab(index);
        // The location as its panel's row shows it, each separator single (H-17).
        StatusEvidence($"Opened tab {index + 1}/{_tabs[_active].Count}: " + ShownLocationPath(location, null));
    }

    private void OpenFocusedInNewTab()
    {
        if (Active.Location is not { } location || Active.Provider is not { } provider ||
            !Active.TryGetFocused(out var entry) || !entry.IsContainer || entry.Has(EntryFlags.Link))
        { _status = "Focus an ordinary folder to open it in a new tab."; return; }
        var child = entry.Kind == EntryKind.Parent ? provider.GetParent(location) :
            provider.GetChildLocation(location, entry);
        if (child is null)
        { _status = "The focused folder is unavailable."; return; }
        OpenNewTab(child);
    }

    private void StepTab(int delta)
    {
        int count = _tabs[_active].Count;
        if (count < 2) { _status = "This panel has one tab. Ctrl+T opens another."; return; }
        ActivateTab((_tabIndex[_active] + count + delta) % count);
        // The location as its panel's row shows it: a server's, an archive's or Find's results too (review round 2, #10).
        StatusEvidence($"Tab {_tabIndex[_active] + 1}/{count}: " +
            (Active.Location is { } shown ? ShownLocationPath(shown, Active.Provider) : ""));
    }

    private void ActivateTab(int index)
    {
        int side = _active;
        if (index == _tabIndex[side]) return;
        CancelPanelFind();
        StopWatchingActivePanel();
        _tabs[side][_tabIndex[side]].Top = _top[side];
        _tabIndex[side] = index;
        var tab = _tabs[side][index];
        _panels[side] = tab.Listing;
        _back[side] = tab.Back;
        _forward[side] = tab.Forward;
        _top[side] = tab.Top;
        WatchActivePanel();
        if (tab.Listing.State == ListingState.Complete) tab.Listing.Refresh();
        else _folderDirty = true;
    }

    private void CloseActiveTab()
    {
        var tabs = _tabs[_active];
        if (tabs.Count == 1) { _status = "Each panel keeps one tab open."; return; }
        var closing = tabs[_tabIndex[_active]];
        if (_origins.Values.Any(origin => ReferenceEquals(origin.Listing, closing.Listing)))
        { _status = "This tab owns a transfer. Close it after that job retires."; return; }
        int oldIndex = _tabIndex[_active];
        int nextIndex = oldIndex == tabs.Count - 1 ? oldIndex - 1 : oldIndex + 1;
        ActivateTab(nextIndex);
        tabs.RemoveAt(oldIndex);
        if (_tabIndex[_active] > oldIndex) _tabIndex[_active]--;
        closing.CloseArchiveViews();
        closing.Listing.Dispose();
        _status = $"Closed tab. This panel has {tabs.Count} open.";
    }

    private PanelVisit CaptureVisit()
    {
        string? focus = Active.TryGetFocused(out var entry) && entry.Kind != EntryKind.Parent ? entry.Name : null;
        return new PanelVisit(Active.Location!, focus);
    }

    private static void PushVisit(List<PanelVisit> history, PanelVisit visit)
    {
        history.Add(visit);
        if (history.Count > 64) history.RemoveAt(0);
    }

    private void NavigateActive(Location location, string? focusName = null)
    {
        // Listing a server folder is the page's own call: its server's questions show at once while the person waits (H-18).
        AwaitServer(location, ListingRuns(Active));
        if (Active.Location == location)
        {
            // Already open: focus the named item there (Go to from an issue or a disk usage row), then reread.
            if (focusName is not null) Active.FocusName(focusName);
            Active.Refresh();
            return;
        }
        if (Active.Location is not null) PushVisit(_back[_active], CaptureVisit());
        _forward[_active].Clear();
        Active.Load(location, focusName);
        _top[_active] = 0;
        PruneArchiveViews(location);
        BeginArchiveRead(location);
        WatchActivePanel();
    }

    private void StepHistory(bool forward) => StepHistory(forward, visitChecked: false);

    private void StepHistory(bool forward, bool visitChecked)
    {
        var from = forward ? _forward[_active] : _back[_active];
        var to = forward ? _back[_active] : _forward[_active];
        if (from.Count == 0 || Active.Location is null)
        {
            _status = forward ? "No next location in this panel." : "No previous location in this panel.";
            return;
        }
        var visit = from[^1];
        // A folder must still be an allowed folder; an archive's file must still be an ordinary file. They stat the path: read
        // off the loop, and the step goes on when they pass, to this very visit (review round 3, pages #3). A refusal names
        // the link (pages #10).
        if (!visitChecked && OuterPath(visit.Location) is { } outer && (visit.Location.IsFileSystem || InArchiveLocation(visit.Location)))
        {
            var location = visit.Location;
            string unavailable = "History location unavailable: ";
            var paths = _paths;
            // Bound to this panel, its tab (whose history list is its own) and this visit: after Tab or a tab switch the
            // other panel's or tab's last visit was stepped to, unchecked (review round 4, #5).
            var asNow = PanelAsNow();
            string checking = "Checking " + TerminalText.PathEvidence(outer) + "…";
            StatusEvidence(checking);
            int generation = _checkingShownBy = _pathCheck + 1;
            CheckOffLoop(outer, () => paths.RefusalShown(outer) ?? ((location.IsFileSystem
                    ? TerminalLocalFacts.IsOrdinaryDirectory(location.Path) : TerminalLocalFacts.IsOrdinaryFile(outer))
                    ? null : ""),
                () => asNow() && ReferenceEquals(forward ? _forward[_active] : _back[_active], from) && from.Count > 0 &&
                    ReferenceEquals(from[^1], visit), refusal =>
                {
                    if (refusal is not null)
                    {
                        StatusEvidence(unavailable + (refusal.Length > 0 ? refusal : ShownLocationPath(location, null)));
                        return;
                    }
                    StepHistory(forward, visitChecked: true);
                }, late: message => StatusEvidence(unavailable + message.Shown), dropped: () => DroppedFromStatus(generation, checking));
            return;
        }
        if (!visitChecked && LocationRefusalShown(visit.Location) is { } refused)
        {
            StatusEvidence("History location unavailable: " + refused);
            return;
        }
        from.RemoveAt(from.Count - 1);
        PushVisit(to, CaptureVisit());
        Active.Load(visit.Location, visit.FocusName);
        _top[_active] = 0;
        PruneArchiveViews(visit.Location);
        BeginArchiveRead(visit.Location);
        WatchActivePanel();
        StatusEvidence((forward ? "Forward to " : "Back to ") + ShownLocationPath(visit.Location, null));
    }

    private void PanelFindKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            // Esc puts the focus back where the prompt opened (M-48).
            CancelPanelJump();
            if (ReferenceEquals(_panelFindListing, Active) && PanelFindOriginRow(Active) is >= 0 and var origin)
                Active.SetFocus(origin);
            CancelPanelFind();
            _page = Page.Panels;
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            CancelPanelJump();
            _page = Page.Panels;
            if (FieldText.Length == 0) { _status = "Enter a name fragment to find."; return; }
            _panelFindPattern = FieldText;
            // The focus already jumped to a match as the text was typed: Enter keeps it there, and N or P (n or N with vi
            // keys) go on from it.
            if (Active.TryGetFocused(out var focused) && focused.Name.Contains(FieldText, StringComparison.OrdinalIgnoreCase))
                StatusEvidence("Found " + TerminalText.NameEvidence(focused.Name) + "   " + FindAgainKeys);
            else StartPanelFind(forward: true);
            return;
        }
        string before = FieldText;
        Edit(key, text);
        if (FieldText != before) JumpToTyped();
    }

    /// <summary>
    /// Moves the focus to the first visible name from the row the prompt opened on that starts with the text typed so far,
    /// or else contains it, as mc and ranger jump while typing (M-48). An empty prompt returns to that row.
    /// </summary>
    private void JumpToTyped()
    {
        CancelPanelJump();
        _panelFindProblem = null;
        string typed = FieldText;
        if (_panelFindListing is not { } listing || !ReferenceEquals(listing, Active)) return;
        if (typed.Length == 0) { if (PanelFindOriginRow(listing) is >= 0 and var origin) listing.SetFocus(origin); return; }
        StartPanelJump(listing, typed, ++_panelJumpGeneration, prefix: true);
    }

    /// <summary>
    /// One search of the jump: the names that start with the text, then those that contain it. The listing belongs to the
    /// owner loop, so each search starts there and its result is checked there; a result that a refresh made stale
    /// meanwhile searches the listing again as it is now.
    /// </summary>
    private void StartPanelJump(ListingModel listing, string typed, int generation, bool prefix)
    {
        var stop = _panelJumpStop = new CancellationTokenSource();
        Task<ListingModel.VisibleSearchResult> pending;
        try
        {
            pending = listing.FindVisibleAsync(Math.Max(0, PanelFindOriginRow(listing)), forward: true, prefix
                ? name => name.StartsWith(typed.AsSpan(), StringComparison.OrdinalIgnoreCase)
                : name => name.Contains(typed.AsSpan(), StringComparison.OrdinalIgnoreCase), stop.Token);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _panelJumpStop = null;
            stop.Dispose();
            return;
        }
        _ = ReceivePanelJumpAsync(pending, listing, typed, generation, prefix, stop);
    }

    /// <summary>The row of the item the S prompt opened on, as the listing is now; the row it had, once the item is gone.</summary>
    private int PanelFindOriginRow(ListingModel listing)
    {
        var (name, row) = _panelFindOrigin;
        if (name is not null && listing.FindStoreIndex(name) is >= 0 and var store && listing.GetVisibleIndex(store) is >= 0 and var now)
            return now;
        return row;
    }

    private async Task ReceivePanelJumpAsync(Task<ListingModel.VisibleSearchResult> pending, ListingModel listing, string typed,
        int generation, bool prefix, CancellationTokenSource stop)
    {
        ListingModel.VisibleSearchResult? found = null;
        try { found = await pending.ConfigureAwait(false); }
        catch (Exception error) when (error is not OutOfMemoryException) { found = null; }
        if (!_owner.TryPost(() =>
        {
            try
            {
                if (ReferenceEquals(_panelJumpStop, stop)) _panelJumpStop = null;
                if (_disposed || found is null || generation != _panelJumpGeneration || VisiblePage != Page.PanelFind ||
                    !ReferenceEquals(Active, listing)) return;
                if (!found.IsCurrent) StartPanelJump(listing, typed, generation, prefix);
                else if (found.Row >= 0) listing.SetFocus(found.Row);
                else if (prefix) StartPanelJump(listing, typed, generation, prefix: false);
                else _panelFindProblem = "No visible name contains " + TerminalText.NameEvidence(typed);
                Changed?.Invoke();
            }
            finally { stop.Dispose(); }
        }, stop.Dispose)) stop.Dispose();
    }

    private void CancelPanelJump()
    {
        ++_panelJumpGeneration;
        CancelWork(_panelJumpStop);
        _panelJumpStop = null;
    }

    private void LocationKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.Panels; return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            _page = Page.Panels;
            try
            {
                string typed = FieldText;
                if (typed.Length == 0) throw new IOException("Enter an existing directory or remote address.");
                if (_providers.IsRegistered(Schemes.Mtp) && typed.Equals("mtp:", StringComparison.OrdinalIgnoreCase))
                {
                    NavigateActive(MtpProvider.Devices);
                    _history.Remember(TerminalPromptHistory.Location, "mtp:");
                    _status = "Phones and cameras: Enter browses; F3 views; F5 copies files to a local TARGET.";
                    return;
                }
                if (_providers.IsRegistered(Schemes.Mtp) && typed.StartsWith("mtp:", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Use mtp: to list devices, then Enter to navigate their storages.");
                if (OperatingSystem.IsWindows() && (typed.StartsWith("reg:", StringComparison.OrdinalIgnoreCase) ||
                    Active.Location is { Scheme: Schemes.Registry } && !Path.IsPathFullyQualified(typed)))
                {
                    var registry = new WindowsRegistryProvider();
                    if (registry.TryParse(typed, Active.Location, out var keyLocation) && keyLocation is not null)
                    {
                        NavigateActive(keyLocation);
                        _history.Remember(TerminalPromptHistory.Location, typed);
                        StatusEvidence("Opened " + TerminalText.BarePathEvidence(registry.GetDisplayPath(keyLocation)) +
                            (RegistryHkcuWritable(keyLocation) ? "; F7 key, T value, F2 rename, F4 edit, F8 delete."
                                : "; this root is read-only in the terminal."));
                        return;
                    }
                    throw new IOException("Use reg: from a local panel, or a full HKCU/HKLM/HKU/HKCR/HKCC key path within Registry.");
                }
                if (typed.Contains("://", StringComparison.Ordinal))
                {
                    if (_remote is null) throw new IOException("Remote connections require an installed Unix terminal host.");
                    if (!Uri.TryCreate(typed, UriKind.Absolute, out var address) || address.UserInfo.Contains(':'))
                    {
                        _field.Set("");
                        throw new IOException("Use a valid remote address without an embedded password; FileCat asks privately.");
                    }
                    if (!_remote.TryParse(typed, Active.Location, out var remoteLocation) || remoteLocation is null)
                        throw new IOException("Use sftp://, sftp+agent://, ftpes://, ftps:// or ftp:// with a host and optional path.");
                    NavigateActive(remoteLocation);
                    _history.Remember(TerminalPromptHistory.Location, typed.Trim());
                    StatusEvidence((typed.TrimStart().StartsWith("sftp+agent://", StringComparison.OrdinalIgnoreCase)
                        ? "Connecting with SSH agent to " : "Connecting to ") +
                        TerminalText.BarePathEvidence(_remote.Provider.GetDisplayPath(remoteLocation)));
                    return;
                }
                Location? origin = Active.Location;
                if (origin is not { IsFileSystem: true } && !Path.IsPathFullyQualified(typed))
                    throw new IOException("Enter an absolute local path, or a full remote address.");
                string home = HomeFolder();
                if (home.Length > 0 && (typed == "~" || typed.StartsWith("~/", StringComparison.Ordinal) ||
                    OperatingSystem.IsWindows() && typed.StartsWith("~" + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                    typed = Path.Join(home, typed[1..].TrimStart('/', Path.DirectorySeparatorChar));
                string path = Path.IsPathFullyQualified(typed) ? Path.GetFullPath(typed) : Path.GetFullPath(typed, origin!.Path);
                GoToCheckedLocalFolder(path, remember: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            { _status = "Location unchanged: " + ex.Message; }
            return;
        }
        // Up and Down recall, Tab completes folders and open provider locations (M-36).
        if (PromptKey(TerminalPromptHistory.Location, key, Completes.Folders) != PromptOutcome.Unhandled) return;
        Edit(key, text);
    }

    /// <summary>The account's home folder, as the desktop's Go to home folder takes it; empty when the account has none.</summary>
    private string HomeFolder() => HomeForTests ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>
    /// The ACTIVE panel goes to a local folder as a typed location does. The path's refusal and the folder's kind stat
    /// it: read off the loop, and the panel goes there when they pass (review round 3, pages #3). Refused, the status
    /// names why (pages #10). With <paramref name="remember"/>, the location prompt's history keeps the path.
    /// </summary>
    private void GoToCheckedLocalFolder(string path, bool remember)
    {
        PathUtil.RefuseAmbiguousUnixName(path);
        var paths = _paths;
        // Bound to this panel and tab as they show now (review round 4, #5): a tab switch carried the path to the other.
        var asNow = PanelAsNow();
        string checking = "Checking " + TerminalText.PathEvidence(path) + "…";
        StatusEvidence(checking);
        int generation = _checkingShownBy = _pathCheck + 1;
        CheckOffLoop(path, () => paths.RefusalShown(path) ?? (TerminalLocalFacts.IsOrdinaryDirectory(path) ? null
                : TerminalText.Evidence("The location is not an existing ordinary directory.")),
            asNow, refusal =>
            {
                if (refusal is not null) { StatusEvidence("Location unchanged: " + refusal); return; }
                NavigateActive(Location.FileSystem(path));
                if (remember) _history.Remember(TerminalPromptHistory.Location, path);
                StatusEvidence("Opened " + TerminalText.PathEvidence(path));
            }, late: message => StatusEvidence("Location unchanged: " + message.Shown),
            dropped: () => DroppedFromStatus(generation, checking));
    }

    /// <summary>
    /// ~ or the shared Go to home folder command (the desktop's key): the ACTIVE panel goes to the account's home
    /// folder, checked as a typed location is. It also leaves a Registry or device panel, as Ctrl+L does.
    /// </summary>
    private void GoHome()
    {
        CancelPanelFind();
        string home = HomeFolder();
        if (string.IsNullOrEmpty(home)) { _status = "Location unchanged: this account has no home folder."; return; }
        try { GoToCheckedLocalFolder(Path.GetFullPath(home), remember: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { _status = "Location unchanged: " + ex.Message; }
    }

    private void OpenCreateItem(JobKind kind) => OpenCreateItem(kind, pathChecked: false);

    private void OpenCreateItem(JobKind kind, bool pathChecked)
    {
        if (InArchive(Active))
        {
            if (kind == JobKind.CreateDirectory) OpenArchiveFolder();
            else RefuseInArchive();
            return;
        }
        const string Refused = "Open an ordinary folder in the private fixture before creating an item.";
        if (ExitPending()) return;
        if (Active.Location is not { IsFileSystem: true } parent) { _status = Refused; return; }
        // The folder's refusal stats its path: read off the loop, and the page opens when it passes (review round 3, past pages #3's list).
        if (!pathChecked) { WhenPanelPathAllowed(parent.Path, () => OpenCreateItem(kind, pathChecked: true), Refused); return; }
        int generation = ++_createGeneration;
        _createParent = parent;
        _createKind = kind;
        _createEvidence = null;
        _createProblem = null;
        _field.Set("", 255);
        _page = Page.CreateItem;
        _ = ReceiveCreateEvidenceAsync(_io.RunOwned(PathUtil.GetDeviceKey(parent.Path), IoPriority.Interactive,
            ct => DestinationPathReview.Capture(parent.Path, _jobs.FileOperations, ct.ThrowIfCancellationRequested),
            CancellationToken.None), parent, generation);
    }

    private async Task ReceiveCreateEvidenceAsync(Task<DestinationPathReview> pending, Location parent, int generation)
    {
        DestinationPathReview? evidence = null;
        string? problem = null;
        try { evidence = await pending.ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { problem = ex.Message; }
        _owner.TryPost(() =>
        {
            if (_disposed || !IsLive(Page.CreateItem) || generation != _createGeneration || _createParent != parent) return;
            _createEvidence = evidence;
            // A paste refused meanwhile keeps its reason until the next edit.
            _createProblem = problem ?? _createProblem;
            Changed?.Invoke();
        });
    }

    private void CreateItemKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { CloseCreateItem(); return; }
        if (key == new KeyChord("Enter", KeyMods.None)) { SubmitCreateItem(); return; }
        if (Edit(key, text)) _createProblem = null;
    }

    private void SubmitCreateItem() => SubmitCreateItem(pathChecked: false);

    private void SubmitCreateItem(bool pathChecked)
    {
        if (!CanAccept) { _sizeBlockedApproval = true; return; }
        // The new path's refusal stats every folder on it: read off the loop, before admission, and the item is created when
        // it passes, for this very name (review round 3, past pages #3's list). A name the checks below refuse goes straight to them.
        if (!pathChecked && _createParent is { } checkParent && _createEvidence is not null &&
            PathUtil.ValidateNewName(FieldText) is null && TerminalText.ControlNameProblem(FieldText) is null)
        {
            string typed = FieldText;
            int generation = _createGeneration;
            WhenPathAllowed(Path.Join(checkParent.Path, typed),
                () => _createGeneration == generation && VisiblePage == Page.CreateItem && FieldText == typed,
                () => SubmitCreateItem(pathChecked: true), problem: new(() => _createProblem, value => _createProblem = value));
            return;
        }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost || _createParent is not { } parent ||
                _createEvidence is not { } evidence || Active.Location != parent) return;
            string name = FieldText;
            string? problem = PathUtil.ValidateNewName(name) ?? TerminalText.ControlNameProblem(name);
            if (problem is null && System.Text.Encoding.UTF8.GetByteCount(name) > 255)
                problem = "This Linux filesystem accepts at most 255 UTF-8 bytes in one name.";
            if (problem is not null) { _createProblem = problem; return; }
            // The new path's refusal was read before admission, off the loop.
            try
            {
                var job = _jobs.Submit(new JobRequest
                {
                    Kind = _createKind, Destination = parent, NewName = name,
                    ExpectedDestinationPath = evidence,
                });
                _status = $"{job.ShortId} {(_createKind == JobKind.CreateDirectory ? "folder" : "empty file")} creation accepted - F12 opens Operations";
                CloseCreateItem();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            { _createProblem = ex.Message; }
        }
    }

    private void CloseCreateItem()
    {
        ++_createGeneration;
        _createParent = null;
        _createEvidence = null;
        _createProblem = null;
        _sizeBlockedApproval = false;
        ClosePage(Page.CreateItem);
    }

    private void StartPanelFind(bool forward)
    {
        if (_panelFindPattern is not { Length: > 0 } pattern)
        { _status = $"Press {FindKey} to find a name in the active panel."; return; }
        CancelPanelFind();
        var listing = Active;
        int generation = ++_panelFindGeneration;
        var stop = _panelFindStop = new CancellationTokenSource();
        int focus = listing.FocusedIndex;
        int start = focus < 0 ? 0 : focus + (forward ? 1 : -1);
        StatusEvidence($"Finding {TerminalText.NameEvidence(pattern)}… Esc or Ctrl+C cancels");
        Task<ListingModel.VisibleSearchResult> pending;
        try { pending = listing.FindVisibleAsync(start, forward,
            name => name.Contains(pattern.AsSpan(), StringComparison.OrdinalIgnoreCase), stop.Token); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _panelFindStop = null;
            stop.Dispose();
            _status = "Find could not start: " + ex.Message;
            return;
        }
        _ = ReceivePanelFindAsync(pending, listing, pattern, focus, generation, stop);
    }

    private async Task ReceivePanelFindAsync(Task<ListingModel.VisibleSearchResult> pending, ListingModel listing,
        string pattern, int focusAtStart, int generation, CancellationTokenSource stop)
    {
        ListingModel.VisibleSearchResult? result = null;
        string? error = null;
        try { result = await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { error = ex.Message; }
        if (!_owner.TryPost(() =>
        {
            try
            {
                if (generation == _panelFindGeneration) _panelFindStop = null;
                if (_disposed || generation != _panelFindGeneration || !IsLive(Page.Panels) ||
                    !ReferenceEquals(Active, listing)) return;
                if (error is not null) _status = "Find stopped: " + error;
                else if (result is not { IsCurrent: true }) _status = $"The listing changed; press {FindKey} to search it again.";
                else if (listing.FocusedIndex != focusAtStart)
                    _status = "Focus changed; press " + (_viKeys ? "n or N" : "N or P") + " to search from here.";
                else if (result.Row < 0) StatusEvidence("No visible name contains " + TerminalText.NameEvidence(pattern));
                // The search wraps around: finding the focused row again means it is the only match.
                else if (result.Row == focusAtStart)
                    StatusEvidence("Only " + TerminalText.NameEvidence(listing.GetVisible(result.Row).Name) + " contains " +
                        TerminalText.NameEvidence(pattern) + "; there is no other match.");
                else
                {
                    listing.SetFocus(result.Row);
                    StatusEvidence("Found " + TerminalText.NameEvidence(listing.GetVisible(result.Row).Name) +
                        "   " + FindAgainKeys);
                }
                Changed?.Invoke();
            }
            finally { stop.Dispose(); }
        }, stop.Dispose)) stop.Dispose();
    }

    private void CancelPanelFind()
    {
        ++_panelFindGeneration;
        CancelWork(_panelFindStop);
        _panelFindStop = null;
    }

    private void OpenViewer(bool hex)
    {
        if (ExitPending()) return;
        if (!_exitWhenIdle && Active.Location is { Scheme: Schemes.Recovery }) { OpenRecoveryViewer(hex); return; }
        if (!_exitWhenIdle && InArchive(Active)) { OpenMemberViewer(hex); return; }
        if (!_exitWhenIdle && Active.Location is { Scheme: Schemes.Sftp }) { OpenRemoteViewer(hex); return; }
        if (!_exitWhenIdle && Active.Location is { Scheme: Schemes.Mtp }) { OpenMtpViewer(hex); return; }
        if (_exitWhenIdle || Active.Location is not { IsFileSystem: true } location ||
            !Active.TryGetFocused(out var entry) || entry.Kind != EntryKind.File ||
            entry.Has(EntryFlags.Link) || entry.Has(EntryFlags.Offline | EntryFlags.Unavailable | EntryFlags.Protected))
        {
            StatusEvidence(Active.TryGetFocused(out var focused) && focused.Has(EntryFlags.Link)
                ? TerminalText.NameEvidence(focused.Name) + " is a symbolic link" +
                  (FactsFor(Active, focused)?.LinkTarget is { } target ? " -> " + TerminalText.PathEvidence(target) : "") +
                  "; the viewer opens ordinary files only. Enter follows the link."
                : "Choose an ordinary local file for the read-only viewer.");
            return;
        }
        string path = Path.Join(location.Path, entry.Name);
        var (size, modified) = (entry.Size, entry.Modified);
        // The file's refusal stats its path: read off the loop (review round 4, #7).
        WhenPanelPathAllowed(path, () => OpenViewerAt(path, size, modified, hex, Page.Panels));
    }

    /// <summary>The read-only viewer for one local file, refused if it changed since it was listed; Esc returns to
    /// <paramref name="returnTo"/>.</summary>
    private void OpenViewerAt(string path, long listedSize, long listedModified, bool hex, Page returnTo) =>
        OpenViewerWith(() =>
        {
            var source = HeldContentSource.Open(path);
            try
            {
                var revision = source.GetRevision() ?? throw new IOException("File revision is unavailable.");
                if (listedSize >= 0 && revision.Length != listedSize ||
                    listedModified > 0 && revision.ModifiedTicks != listedModified)
                    throw new IOException("The selected file changed since listing. Refresh the panel and select it again.");
                return source;
            }
            catch { source.Dispose(); throw; }
        }, hex, returnTo, "Opening the selected file without following links…", "Read-only held file");

    /// <summary>The read-only viewer over a content pin opened (and checked) off the terminal loop.</summary>
    /// <param name="caution">A warning about the content itself (recovered bytes that are not all its own), kept on screen
    /// for as long as the viewer is open: a message would be replaced by the next key's.</param>
    private void OpenViewerWith(Func<IHeldContentSource> open, bool hex, Page returnTo, string opening, string opened,
        string? caution = null)
    {
        CloseViewer();
        int generation = ++_viewerGeneration;
        _viewerReturn = returnTo;
        _viewerMessage = opening;
        _viewerOpening = true;
        // What it shows, for the messages that name it ("Read-only recovered content" is no held file).
        _viewerOpened = opened;
        _viewerSubject = opened.StartsWith("Read-only ", StringComparison.Ordinal) ? opened["Read-only ".Length..].Split(';')[0] : "file";
        _page = Page.Viewer;
        _ = Task.Run(() =>
        {
            TerminalContentViewer? viewer = null;
            string? error = null;
            try
            {
                IHeldContentSource? source = open();
                try
                {
                    byte[] prefix = new byte[(int)Math.Min(4096, source.Length)];
                    int read = source.Read(0, prefix);
                    viewer = new TerminalContentViewer(source, TextDecoding.Detect(prefix.AsSpan(0, read)), hex);
                    source = null;
                }
                finally { source?.Dispose(); }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { error = TerminalText.Reason(ex); }
            if (!_owner.TryPost(() =>
            {
                if (generation == _viewerGeneration) _viewerOpening = false;
                if (_disposed || !IsLive(Page.Viewer) || generation != _viewerGeneration)
                { viewer?.Dispose(); return; }
                _viewer = viewer;
                if (viewer is not null) viewer.TabStop = _tabStop;
                _viewerPollDue = Environment.TickCount64 + 1000;
                // FileCat's own words stay as they are; an exception's text is escaped where it is set.
                _viewerMessage = error is not null ? TerminalText.Evidence(error) : viewer!.IsStillNamed() ? opened :
                    "The name changed after opening; reading the held original.";
                _viewerCaution = error is null ? caution : null;
                if (viewer is not null)
                {
                    viewer.PageLoaded += () => _owner.TryPost(() =>
                    {
                        if (!_disposed && ReferenceEquals(_viewer, viewer)) Changed?.Invoke();
                    });
                }
                Changed?.Invoke();
            }, () => viewer?.Dispose())) viewer?.Dispose();
        });
    }

    private void ViewerKey(KeyChord key, string? text)
    {
        if (_viewerInspectMode) { ViewerInspectKey(key); return; }
        if (HelpReadabilityEnabled && !_viewerDash && TerminalInput.TypesLetter(key, text, 'H'))
        {
            OpenHelpPage();
            return;
        }
        if (_viewerSearchStop is not null)
        {
            if (key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("C", KeyMods.Ctrl))
                CancelViewerSearch();
            return;
        }
        if (_viewerGoStop is not null)
        {
            if (key == new KeyChord("Escape", KeyMods.None) || key == new KeyChord("C", KeyMods.Ctrl))
                CancelViewerGoTo();
            return;
        }
        bool escape = key == new KeyChord("Escape", KeyMods.None);
        // A message belongs to the key that set it (L-29): the next key gives the header back its place (L-33), and sets
        // its own message if it has one.
        if (!_viewerDash && _viewer is not null) _viewerMessage = _viewerOpened;
        // Following the end (F): Esc or Ctrl+C only stops it; any other key stops it and then acts (M-35).
        if (_viewerFollow is not null)
        {
            StopViewerFollow();
            _viewerMessage = "Stopped following the end.";
            if (escape || key == new KeyChord("C", KeyMods.Ctrl)) return;
        }
        // less's option prefix: -S wraps or pans long lines, -N shows or hides the line numbers; Esc drops the prefix.
        if (_viewerDash && _viewer is { } options)
        {
            _viewerDash = false;
            if (TerminalInput.TypesLetter(key, text, 'S'))
            {
                options.Wrap = !options.Wrap;
                _viewerMessage = options.Wrap ? "Long lines wrap; -S again pans them." : "Long lines pan; -S again wraps them.";
            }
            else if (TerminalInput.TypesLetter(key, text, 'N'))
            {
                options.ShowLineNumbers = !options.ShowLineNumbers;
                _viewerMessage = options.ShowLineNumbers
                    ? "Line numbers shown; -N again hides them." : "Line numbers hidden; -N again shows them.";
            }
            else if (TerminalInput.TypesLetter(key, text, 'x'))
            {
                // less's -x: the tab stops, for this viewer, the next ones and file diff (H-08's configurable stop).
                _tabStop = _tabStop == 8 ? 4 : _tabStop == 4 ? 2 : 8;
                options.TabStop = _tabStop;
                _viewerMessage = $"Tab stops every {_tabStop} cells; -x again changes them.";
            }
            else if (TerminalInput.TypesLetter(key, text, 'M'))
            {
                // A minimal view as less has: the content on every row but one status row, for this session (L-33).
                _viewerMinimal = !_viewerMinimal;
                _viewerMessage = _viewerMinimal ? "Minimal view: one status row; -M again shows the header and keys."
                    : "Full view; -M again shows the content with one status row.";
            }
            else _viewerMessage = escape ? _viewerOpened : ViewerOptionsHint;
            return;
        }
        // q closes, as in less; a command letter, so Q does too (M-47).
        if (escape || TerminalInput.TypesLetter(key, text, 'q') || TerminalInput.TypesLetter(key, text, 'Q'))
        {
            CloseViewer();
            _page = _viewerReturn == Page.SearchResults && _search is not null ? Page.SearchResults
                : _viewerReturn == Page.RecoveryEvidence && _recoveryEvidence is not null ? Page.RecoveryEvidence : Page.Panels;
            return;
        }
        if (_viewer is not { } viewer) return;
        // / searches forward and ? backward; : goes to a line or byte; - takes one of less's options (M-35).
        if (TerminalInput.Produces(key, text, "/") || TerminalInput.Produces(key, text, "?"))
        {
            _viewerPromptBackward = text == "?";
            _field.Set("", 256);
            _page = Page.ViewerSearch;
            return;
        }
        if (TerminalInput.Produces(key, text, ":")) { _field.Set("", 64); _page = Page.ViewerGoTo; return; }
        if (TerminalInput.Produces(key, text, "-")) { _viewerDash = true; _viewerMessage = ViewerOptionsHint; return; }
        // less's motion and search letters match the character typed (M-47): g top, G end, n again, N the other way.
        int half = Math.Max(1, ViewerRows / 2);
        if (TerminalInput.TypesLetter(key, text, 'g')) viewer.Home();
        else if (TerminalInput.TypesLetter(key, text, 'G')) viewer.End(_width, ViewerRows);
        else if (TerminalInput.TypesLetter(key, text, 'j') || TerminalInput.TypesLetter(key, text, 'e')) viewer.LineDown(_width);
        else if (TerminalInput.TypesLetter(key, text, 'k') || TerminalInput.TypesLetter(key, text, 'y')) viewer.LineUp(_width);
        else if (TerminalInput.TypesLetter(key, text, 'd')) { for (int i = 0; i < half; i++) viewer.LineDown(_width); }
        else if (TerminalInput.TypesLetter(key, text, 'u')) { for (int i = 0; i < half; i++) viewer.LineUp(_width); }
        else if (TerminalInput.TypesLetter(key, text, 'f') || TerminalInput.Produces(key, text, " ") ||
                 key == new KeyChord("Space", KeyMods.None))
            viewer.Forward(_viewerNextOffset);
        else if (TerminalInput.TypesLetter(key, text, 'b')) viewer.PageUp(_width, ViewerRows);
        else if (TerminalInput.TypesLetter(key, text, 'n')) StartViewerSearch(repeat: true, backward: _viewerSearchBackward);
        else if (TerminalInput.TypesLetter(key, text, 'N')) StartViewerSearch(repeat: true, backward: !_viewerSearchBackward);
        else if (TerminalInput.TypesLetter(key, text, 'p')) StartViewerSearch(repeat: true, backward: true);
        else if (TerminalInput.TypesLetter(key, text, 'F')) { StartViewerFollow(viewer); return; }
        else
        {
            // Command letters take either case (M-47).
            if (key.Mods == KeyMods.Shift && key.Key is "C" or "I" or "R") key = new KeyChord(key.Key, KeyMods.None);
            if (key.Mods != KeyMods.None) return;
            switch (key.Key)
            {
                case "PageDown": viewer.Forward(_viewerNextOffset); break;
                case "PageUp": viewer.PageUp(_width, ViewerRows); break;
                case "Down": viewer.LineDown(_width); break;
                case "Up": viewer.LineUp(_width); break;
                case "Left" when !viewer.Hex && !viewer.Wrap: viewer.Pan(-16); break;
                case "Right" when !viewer.Hex && !viewer.Wrap: viewer.Pan(16); break;
                case "Home": viewer.Home(); break;
                case "End": viewer.End(_width, ViewerRows); break;
                case "Tab": viewer.ToggleHex(_width); ResetViewerSearch(); break;
                case "F8": viewer.CycleEncoding(); ResetViewerSearch(); break;
                // Tab markers on or off (H-08).
                case "C" when !viewer.Hex: viewer.ShowControls = !viewer.ShowControls; break;
                case "S" when !viewer.Hex:
                    if (!viewer.SyntaxAvailable) _viewerMessage = "Syntax colors need versioned, seekable C#, JSON, XML, Markdown, shell, Python or PowerShell content.";
                    else if (TerminalLook.Current.Kind == LookKind.Monochrome) _viewerMessage = "Syntax colors are unavailable in monochrome; the text stays plain.";
                    else
                    {
                        viewer.SyntaxEnabled = !viewer.SyntaxEnabled;
                        _viewerMessage = viewer.SyntaxEnabled ? "Syntax colors on; uncertain or oversized lines stay plain." : "Syntax colors off.";
                    }
                    break;
                case "I": OpenViewerInspect(viewer); return;
                case "R":
                    if (_viewerPolling) { _viewerMessage = $"Checking the {_viewerSubject}…"; break; }
                    try
                    {
                        bool changed = viewer.Refresh();
                        _viewerMessage = !viewer.IsStillNamed() ? "The name changed; reading the held original." :
                            changed ? "Its bytes changed; cached pages were retired." : $"The {_viewerSubject} is unchanged.";
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { _viewerMessage = "Refresh failed: " + TerminalText.Evidence(ex.Message); }
                    break;
            }
        }
        EnsureViewerLine();
    }

    /// <summary>
    /// The rows of text or hex a viewer screen shows: all but the six of its header and keys, the status being part of the
    /// header (L-33), or all but one with less's minimal prompt (-M).
    /// </summary>
    private int ViewerRows => Math.Max(1, _viewerMinimal ? _height - 1 : _height - 6);

    /// <summary>less's minimal prompt (-M, L-33): the content takes every row but a last status row, for this session.</summary>
    private bool _viewerMinimal;

    private CancellationTokenSource? _viewerLineStop;
    private long _viewerLineFailedAt = -1;

    /// <summary>
    /// After a jump, End or a change of encoding the top line's number is unknown: count it off the loop (a bounded scan
    /// from the nearest checkpoint) and show it when the top is still the same place.
    /// </summary>
    private void EnsureViewerLine()
    {
        if (_viewer is not { } viewer || viewer.Hex || viewer.TopLine is not null || _viewerLineStop is not null ||
            viewer.Offset == _viewerLineFailedAt)
            return;
        long offset = viewer.Offset;
        var stop = _viewerLineStop = new CancellationTokenSource();
        _ = Task.Factory.StartNew(() =>
        {
            long? line = null;
            try { line = viewer.ComputeLine(offset, stop.Token); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or
                ObjectDisposedException or InvalidOperationException) { }
            if (!_owner.TryPost(() =>
            {
                try
                {
                    if (ReferenceEquals(_viewerLineStop, stop)) _viewerLineStop = null;
                    if (_disposed || !ReferenceEquals(_viewer, viewer) || stop.IsCancellationRequested) return;
                    if (line is { } found) viewer.SetTopLine(offset, found);
                    else _viewerLineFailedAt = offset;
                    // The place may have moved meanwhile: count again for the new top.
                    EnsureViewerLine();
                    Changed?.Invoke();
                }
                finally { stop.Dispose(); }
            }, stop.Dispose)) stop.Dispose();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal void PollViewer()
    {
        if (_ctrlQAt != 0 && !QuitPending)
        {
            // Ctrl+Q's three seconds ran out: redraw so its hint leaves the key row.
            _ctrlQAt = 0;
            Changed?.Invoke();
        }
        FlushDeferredRefreshes();
        if (_disposed || _viewerPolling || _viewerSearchStop is not null || _viewerGoStop is not null ||
            !IsLive(page => page is Page.Viewer or Page.ViewerSearch or Page.ViewerGoTo) || _viewer is not { } viewer)
            return;
        long now = Environment.TickCount64;
        if (now < _viewerPollDue) return;
        _viewerPollDue = now + 1000;
        _viewerPolling = true;
        _ = Task.Run(() =>
        {
            bool changed = false, named = false;
            string? error = null;
            try { changed = viewer.Refresh(); named = viewer.IsStillNamed(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { error = ex.Message; }
            _owner.TryPost(() =>
            {
                if (_disposed || !ReferenceEquals(_viewer, viewer)) return;
                _viewerPolling = false;
                string? message = error is not null ? "File check failed: " + TerminalText.Evidence(error) :
                    !named ? "The name changed or is unavailable; reading the held original." :
                    changed ? "Held file changed externally; showing its current bytes." : null;
                if (message is not null && message != _viewerMessage)
                {
                    _viewerMessage = message;
                    Changed?.Invoke();
                }
                else if (changed) Changed?.Invoke();
            });
        });
    }

    private void ViewerGoToKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.Viewer; return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            _page = Page.Viewer;
            if (_viewer is not { } viewer) return;
            // A line, @decimal byte or 0xhex byte, as the vi palette also takes it (M-47).
            if (ViewerTarget(FieldText, viewer.Hex) is not { } target)
            {
                _viewerMessage = "Enter a positive line, @decimal byte, or 0xhex byte offset; press : to retry.";
                return;
            }
            GoToViewerTarget(viewer, target);
            return;
        }
        Edit(key, text);
    }

    private void StartViewerLineGoTo(TerminalContentViewer viewer, long line)
    {
        int generation = ++_viewerGoGeneration;
        var stop = _viewerGoStop = new CancellationTokenSource();
        _viewerMessage = $"Finding line {UiCount(line)}… Esc or Ctrl+C cancels";
        _ = Task.Run(() =>
        {
            long? offset = null;
            string? error = null;
            long lastReport = 0;
            try
            {
                offset = viewer.FindLine(line, stop.Token, scanned =>
                {
                    if (scanned - lastReport < 16L * 1024 * 1024) return;
                    lastReport = scanned;
                    _owner.TryPost(() =>
                    {
                        if (!_disposed && generation == _viewerGoGeneration && ReferenceEquals(_viewer, viewer))
                        {
                            _viewerMessage = $"Finding line {UiCount(line)}… {UiCount(scanned / (1024 * 1024))} MiB scanned. Esc or Ctrl+C cancels";
                            Changed?.Invoke();
                        }
                    });
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException) { error = ex.Message; }
            if (!_owner.TryPost(() =>
            {
                try
                {
                    if (_disposed || generation != _viewerGoGeneration || !ReferenceEquals(_viewer, viewer)) return;
                    _viewerGoStop = null;
                    if (error is not null) _viewerMessage = "Line lookup stopped: " + TerminalText.Evidence(error);
                    else if (offset is null) _viewerMessage = $"Line {UiCount(line)} is beyond the end of this {_viewerSubject}.";
                    else { viewer.Jump(offset.Value, line); _viewerMessage = $"Line {UiCount(line)} at byte 0x{offset:X}."; }
                    Changed?.Invoke();
                }
                finally { stop.Dispose(); }
            }, stop.Dispose)) stop.Dispose();
        });
    }

    private void CancelViewerGoTo()
    {
        ++_viewerGoGeneration;
        CancelWork(_viewerGoStop);
        _viewerGoStop = null;
        _viewerMessage = $"Line lookup canceled. The {_viewerSubject} is still open.";
    }

    private void ViewerSearchKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.Viewer; return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            if (FieldText.Length == 0) { _viewerMessage = "Enter a nonempty search pattern."; return; }
            _viewerSearchPattern = FieldText;
            _viewerSearchMatch = -1;
            _viewerSearchBackward = _viewerPromptBackward;
            _page = Page.Viewer;
            StartViewerSearch(repeat: false, backward: _viewerSearchBackward);
            return;
        }
        Edit(key, text);
    }

    private void StartViewerSearch(bool repeat, bool backward)
    {
        if (_viewer is not { } viewer || _viewerSearchStop is not null) return;
        if (_viewerSearchPattern is not { Length: > 0 } pattern)
        { _viewerMessage = "Press / or ? to enter a search pattern."; return; }
        int generation = ++_viewerSearchGeneration;
        var stop = _viewerSearchStop = new CancellationTokenSource();
        long from = repeat && _viewerSearchMatch >= 0
            ? Math.Clamp(_viewerSearchMatch + (backward ? 0 : 1), 0, viewer.Length)
            : viewer.Offset;
        _viewerMessage = $"Searching {(backward ? "backward" : "forward")} from 0x{from:X}… Esc or Ctrl+C cancels";
        _ = Task.Run(() =>
        {
            long found = -1;
            string? error = null;
            try { found = viewer.Find(pattern, from, backward, stop.Token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            { error = ex.Message; }
            if (!_owner.TryPost(() =>
            {
                try
                {
                    if (_disposed || generation != _viewerSearchGeneration || !ReferenceEquals(_viewer, viewer)) return;
                    _viewerSearchStop = null;
                    if (error is not null) _viewerMessage = "Search stopped: " + TerminalText.Evidence(error);
                    else if (found < 0) _viewerMessage = $"No match {(backward ? "before" : "after")} 0x{from:X}.";
                    else
                    {
                        _viewerSearchMatch = found;
                        viewer.JumpToHit(found, HitLength(viewer, pattern), _width);
                        _viewerMessage = $"Found at 0x{found:X}" + (_viewerSearchBackward ? "   n previous   N next" : "   n next   N previous");
                    }
                    Changed?.Invoke();
                }
                finally { stop.Dispose(); }
            }, stop.Dispose)) stop.Dispose();
        });
    }

    private void CancelViewerSearch()
    {
        ++_viewerSearchGeneration;
        CancelWork(_viewerSearchStop);
        _viewerSearchStop = null;
        _viewerMessage = $"Search canceled. The {_viewerSubject} is still open.";
    }

    /// <summary>How many bytes a hit spans: the hex bytes, or the pattern in the viewer's encoding.</summary>
    private static int HitLength(TerminalContentViewer viewer, string pattern) =>
        viewer.Hex ? FileCat.Core.Content.ContentSearch.ParseHex(pattern)?.Length ?? 1 : Math.Max(1, viewer.EncodedLength(pattern));

    private void ResetViewerSearch()
    {
        CancelViewerSearch();
        _viewerSearchPattern = null;
        _viewerSearchMatch = -1;
        _viewerSearchBackward = false;
        // Tab and F8 start the search afresh; the viewer's own opening words stay ("Read-only recovered content").
        _viewerMessage = _viewerOpened;
    }

    // less's option prefix (-), the open search prompt's direction and the last search's, and following the end (M-35).
    private bool _viewerDash, _viewerPromptBackward, _viewerSearchBackward;
    private System.Threading.Timer? _viewerFollow;
    /// <summary>less's options after -, short enough for the header's row at 60 columns (L-33).</summary>
    private const string ViewerOptionsHint = "-S wraps, -N line numbers, -x tab stops, -M minimal view";

    /// <summary>The tab stops of file content (H-08): 8 cells unless -x in the viewer changed them.</summary>
    private int _tabStop = 8;

    /// <summary>F, as in less: the end of the file, read again four times a second as tail -f does, until a key is pressed.</summary>
    private void StartViewerFollow(TerminalContentViewer viewer)
    {
        StopViewerFollow();
        _viewerMessage = "Following the end of the file; any key stops.";
        System.Threading.Timer? timer = null;
        timer = _viewerFollow = new System.Threading.Timer(_ => _owner.TryPost(() =>
        {
            if (!ReferenceEquals(_viewerFollow, timer)) return;
            if (_disposed || !ReferenceEquals(_viewer, viewer) || !IsLive(Page.Viewer)) { StopViewerFollow(); return; }
            FollowViewerEnd(viewer);
            Changed?.Invoke();
        }), null, 250, 250);
        FollowViewerEnd(viewer);
    }

    /// <summary>One step of following: the held file read again (unless a check is under way), then its last screen.</summary>
    private void FollowViewerEnd(TerminalContentViewer viewer)
    {
        try
        {
            if (!_viewerPolling) viewer.Refresh();
            viewer.End(_width, ViewerRows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StopViewerFollow();
            _viewerMessage = "Following stopped: " + TerminalText.Evidence(ex.Message);
        }
    }

    private void StopViewerFollow()
    {
        _viewerFollow?.Dispose();
        _viewerFollow = null;
    }

    private void CloseViewer()
    {
        _viewerOpening = false;
        StopViewerFollow();
        _viewerDash = false;
        CloseViewerInspect();
        ResetViewerSearch();
        CancelViewerGoTo();
        CancelWork(_viewerLineStop);
        _viewerLineStop = null;
        _viewerLineFailedAt = -1;
        _viewerPolling = false;
        ++_viewerGeneration;
        _viewer?.Dispose();
        _viewer = null;
        _viewerCaution = null;
        _viewerNextOffset = 0;
    }

    private void FilterKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            // Esc keeps the active filter, unless the prompt was emptied: then it clears it, as Enter would.
            if (FieldText.Length == 0 && Active.Filter is not null)
            {
                Active.Filter = null;
                _status = "Filter cleared.";
            }
            _page = Page.Panels;
            return;
        }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            Mask? mask = null;
            // Text without wildcards matches anywhere in a name (txt is *txt*); masks and /regex/ are used as typed.
            if (FieldText.Length > 0 && !Mask.TryParse(FieldText, true, out mask, out var error))
            {
                _status = error ?? "The filter is invalid.";
                return;
            }
            Active.Filter = mask;
            if (mask is not null) _history.Remember(TerminalPromptHistory.Filter, FieldText);
            // The view applies the filter after this key, so counts here would be the previous filter's: the panel header
            // shows the live count.
            StatusEvidence(mask is null ? "Filter cleared." :
                $"Filter {TerminalText.Evidence(mask.Text)} is on; the panel header counts what it shows. / changes it.");
            _page = Page.Panels;
            return;
        }
        if (PromptKey(TerminalPromptHistory.Filter, key) != PromptOutcome.Unhandled) return;
        Edit(key, text);
    }

    /// <summary>Whether the mask prompt marks (+) or unmarks (-) the files it matches.</summary>
    private bool _markMaskSelect;

    private void MarkMaskKey(KeyChord key, string? text)
    {
        if (key == new KeyChord("Escape", KeyMods.None)) { _page = Page.Panels; return; }
        if (key == new KeyChord("Enter", KeyMods.None))
        {
            string typed = FieldText.Length == 0 ? "*" : FieldText;
            if (!Mask.TryParse(typed, out var mask, out var error))
            {
                _status = error ?? "The mask is invalid.";
                return;
            }
            int changed = Active.MarkByMask(mask, _markMaskSelect, includeDirectories: false);
            if (FieldText.Length > 0) _history.Remember(TerminalPromptHistory.Mask, FieldText);
            StatusEvidence($"{(_markMaskSelect ? "Marked" : "Unmarked")} {UiCount(changed)} file{(changed == 1 ? "" : "s")} matching " +
                $"{TerminalText.Evidence(typed)}; {UiCount(Active.MarkedCount)} marked.");
            _page = Page.Panels;
            return;
        }
        if (PromptKey(TerminalPromptHistory.Mask, key) != PromptOutcome.Unhandled) return;
        Edit(key, text);
    }

    private void OpenDuplicateReview()
    {
        if (RefuseInArchive()) return;
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind is not (EntryKind.File or EntryKind.Directory) || entry.Has(EntryFlags.Link) ||
            Active.Location is not { IsFileSystem: true } location)
        { _status = "Focus one ordinary item and clear marks before duplicating it."; return; }
        // The same "name (2).ext" form as Keep both, with the name part selected so typing replaces it.
        string copy = PathUtil.MakeUniqueName(entry.Name, name => Active.FindStoreIndex(name) >= 0,
            entry.Kind == EntryKind.Directory);
        OpenReview(duplicate: true, exactPath: Path.Join(location.Path, copy),
            select: NamePart(location.Path, copy, entry.Kind == EntryKind.Directory));
    }

    /// <summary>
    /// Why the selected items cannot be moved, renamed or deleted now: one is, or holds, this session's own files (its
    /// journals and scratch), which FileCat writes while it runs (the third review renamed a folder above them unwarned).
    /// </summary>
    private string? SessionStateRefusal()
    {
        foreach (var item in Active.GetSelection(includeHiddenMarks: true))
            if (item.FileSystemPath is { } root &&
                (PathUtil.IsSameOrUnder(_paths.Journals, root) || PathUtil.IsSameOrUnder(_paths.Scratch, root)))
                return $"{TerminalText.PathEvidence(root)} holds this FileCat session's own files (journals and scratch), so " +
                    "it is not moved, renamed or deleted while FileCat runs. Quit FileCat first.";
        return null;
    }

    private void OpenRenameReview()
    {
        if (InArchive(Active)) { OpenArchiveRename(); return; }
        if (SessionStateRefusal() is { } busy) { _status = busy; return; }
        // A link is renamed as itself (never what it points to), within its folder.
        if (Active.MarkedCount != 0 || !Active.TryGetFocused(out var entry) ||
            entry.Kind is not (EntryKind.File or EntryKind.Directory) || Active.Location is not { IsFileSystem: true } location)
        { _status = "Focus one file, folder or link and clear marks before renaming it."; return; }
        // The current name with its name part selected: typing replaces it and keeps the extension.
        OpenReview(rename: true, exactPath: Path.Join(location.Path, entry.Name), kind: JobKind.Move,
            select: NamePart(location.Path, entry.Name, entry.Kind == EntryKind.Directory));
    }

    private void OpenReview(bool duplicate = false, string? exactPath = null, JobKind kind = JobKind.Copy,
        bool rename = false, (int Start, int Length)? select = null)
    {
        if (ExitPending()) return;
        if (WaitForListing(() => OpenReview(duplicate, exactPath, kind, rename, select))) return;
        if (Active.Location is { Scheme: Schemes.Recovery })
        {
            if (kind == JobKind.Copy && !duplicate && !rename && exactPath is null) OpenExtractReview();
            else _status = "Deleted-item recovery reads the image only. Use F5 to review a copy to TARGET.";
            return;
        }
        if (Target.Location is { Scheme: Schemes.Recovery })
        { _status = "TARGET is a read-only deleted-item view. Open an ordinary output folder in that panel."; return; }
        if (!duplicate && !rename && exactPath is null && ResultSetProvider.IsResultSet(Active.Location) &&
            Active.MarkedCount > 1 && TryOpenResultBatch(kind)) return;
        if (!duplicate && !rename && exactPath is null && ResultSetProvider.IsResultSet(Active.Location) &&
            Active.Location is { } results && Active.Provider is ResultSetProvider provider && Active.MarkedCount <= 1)
        {
            ItemRef? reference = null;
            if (Active.MarkedCount == 0 && Active.TryGetFocused(out var focused))
                reference = provider.GetItemRef(results, focused);
            else if (Active.MarkedCount == 1)
            {
                var selected = Active.GetSelection(includeHiddenMarks: true);
                try { if (selected.Count == 1) reference = selected[0]; }
                finally { (selected as IDisposable)?.Dispose(); }
            }
            if (reference is not null && !reference.Parent.IsFileSystem)
            {
                if (kind == JobKind.Copy && (InArchiveLocation(reference.Parent) || _remote?.Owns(reference.Parent) == true) ||
                    kind == JobKind.Move && _remote?.Owns(reference.Parent) == true)
                    OpenReferencedTransfer(reference, kind, results, message => _status = message);
                else _status = "This reference needs a connected server or archive original for one-item F5. " +
                    "F6 from nonlocal result sets is not available here.";
                return;
            }
        }
        if (ResultSetProvider.IsResultSet(Active.Location) && Target.Location is not { IsFileSystem: true })
        { _status = "Copy local result-set references into a local TARGET folder. Server references need one-item provider review."; return; }
        if (IsRemote(Active) || IsRemote(Target))
        {
            if (duplicate || rename || exactPath is not null)
                _status = "Duplicate and rename use a local folder; use F5 for a reviewed server copy.";
            else OpenRemoteTransfer(kind);
            return;
        }
        if (InArchive(Active))
        {
            // F5 out of an archive extracts; nothing else changes an archive's members here.
            if (kind == JobKind.Copy && !duplicate && !rename && exactPath is null) OpenExtractReview();
            else RefuseInArchive();
            return;
        }
        if (InArchive(Target) && !duplicate && !rename)
        {
            if (ResultSetProvider.IsResultSet(Active.Location))
            { _status = "Copy result-set references into a local TARGET folder first; archive addition needs original local roots."; return; }
            OpenArchiveAdd(moveSources: kind == JobKind.Move);
            return;
        }
        if (kind == JobKind.Move && ResultSetProvider.IsWorkingSet(Active.Location) &&
            _workingSetStore?.IsReadOnly != false)
        { _status = "This working set cannot save changed references. F6 needs writable set state; F5 copies originals."; return; }
        if (Active.Location is not { IsFileSystem: true } && !ResultSetProvider.IsResultSet(Active.Location) ||
            (!duplicate && !rename && Target.Location is not { IsFileSystem: true }))
        { _status = "This source or target cannot be reviewed for F5/F6. Choose ordinary local folders or connected server folders."; return; }
        if (kind == JobKind.Move && SessionStateRefusal() is { } busy) { _status = busy; return; }
        _duplicateReview = duplicate;
        _renameReview = rename;
        _transferKind = duplicate ? JobKind.Copy : kind;
        var source = Active;
        var target = duplicate || rename ? Active : Target;
        var suggestion = target.Location;
        // A refresh of this same folder only changes its listing. The shared draft reviews the
        // destination's native identity; switching panels or navigating still expires the suggestion.
        Func<bool> suggestionCurrent = () => ReferenceEquals(target, duplicate || rename ? Active : Target) &&
            target.Location == suggestion;
        if (source.MarkedCount > 64)
        {
            int generation = ++_captureGeneration;
            var stop = _captureStop = new CancellationTokenSource();
            _captureCount = source.MarkedCount;
            _page = Page.Capturing;
            _ = ReceiveCapturedDraftAsync(LocalCopyDraft.CaptureAsync(source, suggestion, suggestionCurrent,
                _owner, _io, _jobs.FileOperations, _paths.Refusal, stop.Token), generation, suggestion, stop);
            return;
        }
        _draft = LocalCopyDraft.Capture(source, suggestion,
            suggestionCurrent,
            _owner, _io, _jobs.FileOperations, _paths.Refusal);
        if (_draft is null) { _status = "Focus or mark an item to transfer"; return; }
        EnterReview(suggestion, exactPath, select);
    }

    private async Task ReceiveCapturedDraftAsync(Task<LocalCopyDraft?> pending, int generation,
        Location? suggestion, CancellationTokenSource stop)
    {
        LocalCopyDraft? draft;
        string? failure = null;
        try { draft = await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { stop.Dispose(); return; }
        catch (Exception ex)
        {
            draft = null;
            failure = $"Selection capture failed: {ex.Message}";
        }
        try
        {
            if (!_owner.TryPost(() =>
            {
                try
                {
                    if (_disposed || generation != _captureGeneration || !IsLive(Page.Capturing))
                    { draft?.Dispose(); return; }
                    _captureStop = null;
                    if (draft is null) { ClosePage(Page.Capturing); _status = failure ??
                        $"The selection changed; press {(_transferKind == JobKind.Move ? "F6" : "F5")} to review it again."; }
                    else { _draft = draft; EnterReview(suggestion); }
                    Changed?.Invoke();
                }
                finally { stop.Dispose(); }
            }, () => { draft?.Dispose(); stop.Dispose(); }))
            { draft?.Dispose(); stop.Dispose(); }
        }
        catch { draft?.Dispose(); stop.Dispose(); }
    }

    /// <summary>
    /// Cancels background work whose result may already have been dropped: when the owner loop stops at exit, a dropped
    /// result disposes its token source, and Cancel on a disposed source throws, which stopped Dispose halfway.
    /// </summary>
    private static void CancelWork(CancellationTokenSource? source)
    {
        try { source?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void CancelCapture()
    {
        _captureGeneration++;
        _deleteCapture = false;
        // A capture that never became its review returns nowhere (I-04).
        _usageDeleteReturn = false;
        var stop = _captureStop;
        _captureStop = null;
        CancelWork(stop);
        ClosePage(Page.Capturing);
    }

    /// <summary>The name part of a file (before its extension), or a folder's whole name, inside the joined path.</summary>
    /// <summary>
    /// Every rename prompt opens on the current name with its stem selected (L-60): typing replaces the name part and keeps
    /// the extension; a folder's, a key's or a value's whole name is selected.
    /// </summary>
    private void SetRenameField(TerminalTextField field, string name, bool whole, int limit = 255)
    {
        string stem = whole ? name : FileCat.Core.Resources.NameParts.GetStem(name);
        field.Set(name, limit, 0, stem.Length == 0 ? name.Length : stem.Length);
    }

    private static (int Start, int Length) NamePart(string parent, string name, bool directory)
    {
        string stem = directory ? name : FileCat.Core.Resources.NameParts.GetStem(name);
        if (stem.Length == 0) stem = name;
        return (Path.Join(parent, name).Length - name.Length, stem.Length);
    }

    private void EnterReview(Location? suggestion, string? exactPath = null, (int Start, int Length)? select = null)
    {
        _draft!.PreparationChanged += () => Changed?.Invoke();
        // A capture that finished under Help or Operations becomes the review in its own place on the stack (H-07).
        if (!Become(Page.Capturing, Page.Review)) _page = Page.Review;
        var field = ReviewField;
        string path = exactPath ?? suggestion?.Path ?? "";
        if (select is { } range) field.Set(path, 4096, range.Start, range.Length);
        else field.Set(path);
        _suggested = exactPath is null && suggestion is not null;
        _hidden = true;
        _flatten = ResultSetProvider.IsResultSet(_draft.SourceLocation);
        _mode = exactPath is null ? LocalCopyDestinationMode.AskIfAmbiguous : LocalCopyDestinationMode.ExactName;
        _verify = VerifyMode.Native;
        _rate = 0;
        Prepare();
    }

    /// <summary>The copy review's destination field, wherever the review is on the stack.</summary>
    private TerminalTextField ReviewField => FieldOf(Page.Review) ?? _field;

    private void Prepare()
    {
        var draft = _draft!;
        int generation = ++_probeGeneration;
        _rootIndex = _detailOffset = 0;
        _review = null;
        var input = new LocalCopyInput(ReviewField.Text, _mode, _hidden,
            new(Verify: _verify, RateLimit: _rate, Flatten: _flatten), _suggested,
            Kind: _transferKind, RequireSameParent: _renameReview);
        _ = ReceiveReviewAsync(draft.PrepareAsync(input), generation);
    }

    private async Task ReceiveReviewAsync(Task<LocalCopyReview> pending, int generation)
    {
        LocalCopyReview review;
        try { review = await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        _owner.Post(() =>
        {
            if (_disposed || generation != _probeGeneration || !IsLive(Page.Review)) return;
            _review = review;
            Changed?.Invoke();
        });
    }

    private void ReviewKey(KeyChord key, string? text)
    {
        if (key.Mods == KeyMods.None)
        {
            switch (key.Key)
            {
                case "Escape": CloseReview(); return;
                case "F2" when !_duplicateReview && !_renameReview: _mode = LocalCopyDestinationMode.IntoFolder; Prepare(); return;
                case "F3" when !_duplicateReview && !_renameReview: _mode = LocalCopyDestinationMode.ExactName; _suggested = false; Prepare(); return;
                case "F4" when !_duplicateReview && !_renameReview: _hidden = !_hidden; Prepare(); return;
                case "F5" when _transferKind == JobKind.Copy && !_duplicateReview && !_renameReview &&
                    _draft is { SourceLocation: var source } && ResultSetProvider.IsResultSet(source):
                    _flatten = !_flatten; Prepare(); return;
                case "F6" when _transferKind == JobKind.Copy:
                    _verify = _verify == VerifyMode.Native ? VerifyMode.ReadBack : VerifyMode.Native; Prepare(); return;
                case "F7" when _transferKind == JobKind.Copy:
                    _rate = _rate == 0 ? 1L << 20 : 0; Prepare(); return;
                case "Enter":
                case "F8": Submit(QueueMode.Start); return;
                case "F9": Submit(QueueMode.Queue); return;
                case "PageUp": _detailOffset = Math.Max(0, _detailOffset - 4); return;
                case "PageDown": _detailOffset += 4; return;
            }
        }
        // Left and Right edit the destination; Alt+Left/Right step through the other roots' mappings.
        if (key == new KeyChord("Left", KeyMods.Alt)) { _rootIndex = Math.Max(0, _rootIndex - 1); _detailOffset = 0; return; }
        if (key == new KeyChord("Right", KeyMods.Alt))
        {
            if (_review is { RootCount: > 0 } review) _rootIndex = Math.Min(review.RootCount - 1, _rootIndex + 1);
            _detailOffset = 0;
            return;
        }
        // A copy or move destination recalls with Up and Down and completes paths with Tab (M-36).
        if (!_renameReview && !_duplicateReview)
            switch (PromptKey(TerminalPromptHistory.Destination, key, Completes.Paths, () => { _suggested = false; Prepare(); }))
            {
                case PromptOutcome.Changed: _suggested = false; Prepare(); return;
                case PromptOutcome.Handled: return;
            }
        if (Edit(key, text))
        {
            _suggested = false;
            Prepare();
        }
    }

    /// <summary>A control character in the name a rename, duplicate or exact-name copy would create (an existing
    /// destination folder keeps whatever name it has).</summary>
    private string? NewNameProblem() =>
        _renameReview || _duplicateReview || _mode == LocalCopyDestinationMode.ExactName
            ? TerminalText.ControlNameProblem(Path.GetFileName(FieldText)) : null;

    /// <summary>Edit the active one-line prompt; true when its text changed.</summary>
    private bool Edit(KeyChord key, string? text) => _field.Edit(key, text) == TerminalTextField.Result.Changed;

    private void Submit(QueueMode mode)
    {
        if (!CanAccept)
        {
            _sizeBlockedApproval = true;
            return;
        }
        lock (_admission)
        {
            if (_exitWhenIdle || _foregroundLost || _draft is not { } draft ||
                _review is not { IsPrepared: true } review || !draft.IsCurrent(review) ||
                NewNameProblem() is not null) return;
            var origin = _clipboardReviewOrigin is { IsDisposed: false } clipboardOrigin ? clipboardOrigin : Active;
            try
            {
                var job = draft.Submit(review, mode, _jobs, job =>
                {
                    _origins.TryAdd(job, (origin, draft.SourceLocation, draft.MarkRevision));
                    origin.RememberOperation(job.Request.Sources);
                });
                _status = $"{job.ShortId} accepted - F12 opens Operations";
                NoteClipboardMove(job);
                if (!_renameReview && !_duplicateReview) _history.Remember(TerminalPromptHistory.Destination, FieldText);
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
            { _status = error.Message; }
            finally { CloseReview(); }
        }
    }

    private void CloseReview()
    {
        _probeGeneration++;
        _draft?.Dispose();
        _draft = null;
        _review = null;
        _duplicateReview = false;
        _renameReview = false;
        _transferKind = JobKind.Copy;
        _clipboardReviewOrigin = null;
        _clipboardReview = false;
        _sizeBlockedApproval = false;
        ClosePage(Page.Review);
    }

    /// <summary>
    /// Operations, focused on the first job that waits for a decision, if any: an overlay above the page it is opened
    /// from (H-07), so Esc returns to that page as it was.
    /// </summary>
    private void OpenOperations()
    {
        if (VisiblePage == Page.Operations) return;
        // A waiting server question is the first row, selected (H-18).
        _questionRow = _waitingQuestions.Count > 0 ? 0 : -1;
        // A panel message (a job accepted, a name found) belongs to the panels, not to Operations.
        if (VisiblePage == Page.Panels) _status = "";
        var jobs = _jobs.Jobs;
        var newest = jobs.LastOrDefault();
        if (newest is not null && !ReferenceEquals(newest, _lastOperationsNewestJob))
            SelectJob(jobs, jobs.Count - 1);
        else SelectedJobRow(jobs);
        _lastOperationsNewestJob = newest;
        for (int i = 0; i < jobs.Count; i++)
            if (jobs[i].State == JobState.AwaitingDecision) { SelectJob(jobs, i); break; }
        PushOverlay(Page.Operations);
    }

    /// <summary>
    /// Show a page that is already on the stack as it was, closing what lies above it (a page Operations would open and
    /// that is already open: I over an Interrupted page, Enter on a decision that is already open). Refused, with the
    /// page named, while a page above it holds an admission or a typed word.
    /// </summary>
    private bool UnwindTo(Func<Page, bool> pages)
    {
        int at = _entries.FindLastIndex(entry => pages(entry.Page));
        if (at < 0) return false;
        for (int i = _entries.Count - 1; i > at; i--)
            if (HoldsWork(_entries[i]) is { } holding)
            {
                _status = holding + " is still open. Finish it or press Esc there first.";
                return true;
            }
        while (_entries.Count - 1 > at)
        {
            var top = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
            if (!IsOverlay(top.Page)) CloseOwnPage(top.Page);
        }
        ReturnedTo();
        return true;
    }

    /// <summary>Opens a job's details as D in Operations does, for tests that build a job's counts directly.</summary>
    internal void ShowOperationDetailForTests(Job job)
    {
        if (VisiblePage != Page.Operations) OpenOperations();
        _operationDetailJob = job;
        _operationIssues = false;
        _operationRootIndex = _operationIssueIndex = _detailOffset = 0;
        PushPage(Page.OperationDetail);
    }

    /// <summary>Selects the job on row <paramref name="row"/> (clamped), by identity.</summary>
    private void SelectJob(IReadOnlyList<Job> jobs, int row)
    {
        _jobIndex = jobs.Count == 0 ? 0 : Math.Clamp(row, 0, jobs.Count - 1);
        _selectedJob = jobs.Count == 0 ? null : jobs[_jobIndex];
    }

    /// <summary>
    /// The selected job's row now. A job that left the list gives way to the job on the row it had (or the last one); false
    /// then, so a key that acts on a job does not act on the one that took its place (M-68).
    /// </summary>
    private bool SelectedJobRow(IReadOnlyList<Job> jobs)
    {
        for (int row = 0; row < jobs.Count; row++)
            if (ReferenceEquals(jobs[row], _selectedJob)) { _jobIndex = row; return true; }
        bool had = _selectedJob is not null;
        SelectJob(jobs, _jobIndex);
        return !had;
    }

    private void OperationsKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        var jobs = _jobs.Jobs;
        bool kept = SelectedJobRow(jobs);
        // Waiting server questions are the first rows (H-18): Enter opens one.
        if (QuestionRowKey(key)) return;
        if (jobs.Count == 0 && key.Key is not ("Escape" or "I" or "E" or "Y")) { _status = "No jobs yet."; return; }
        // A key that acts on the selected job waits for it to be shown again when it left the list meanwhile.
        if (!kept && jobs.Count > 0 && key.Key is "P" or "C" or "D" or "U" or "Enter")
        {
            _status = $"The selected job left the list (finished jobs make room for new ones); {jobs[_jobIndex].ShortId} is " +
                "selected now. Press the key again to act on it.";
            return;
        }
        switch (key.Key)
        {
            case "Escape": PopEntry(); break;
            case "Up": SelectJob(jobs, _jobIndex - 1); break;
            case "Down": SelectJob(jobs, _jobIndex + 1); break;
            // Up to 50 finished jobs are kept: PgUp and PgDn step by the rows the list shows (L-56).
            case "PageUp": SelectJob(jobs, _jobIndex - OperationsLayout(jobs).Page); break;
            case "PageDown": SelectJob(jobs, _jobIndex + OperationsLayout(jobs).Page); break;
            case "Home": SelectJob(jobs, 0); break;
            case "End": SelectJob(jobs, jobs.Count - 1); break;
            case "P" when jobs.Count > 0:
                if (jobs[_jobIndex].State == JobState.Running) { jobs[_jobIndex].Pause(); _status = $"Pausing {jobs[_jobIndex].ShortId}."; }
                else if (jobs[_jobIndex].State is JobState.Pausing or JobState.Paused)
                { jobs[_jobIndex].Resume(); _status = $"Resuming {jobs[_jobIndex].ShortId}."; }
                else _status = "Only a running job can pause.";
                break;
            case "C" when jobs.Count > 0:
                if (jobs[_jobIndex].State.IsFinished()) _status = "That job has already ended.";
                else { jobs[_jobIndex].Cancel(); _status = $"Canceling {jobs[_jobIndex].ShortId}; finished items stay."; }
                break;
            case "D" when jobs.Count > 0:
                // Job details already open under this Operations: return to them as they were if they are this job's; one
                // details page stays live (H-07), so another job's are named instead.
                if (IsLive(Page.OperationDetail))
                {
                    if (ReferenceEquals(_operationDetailJob, jobs[_jobIndex])) UnwindTo(page => page == Page.OperationDetail);
                    else _status = "Another job's details are open. Press Esc there, then choose this one.";
                    break;
                }
                PushPage(Page.OperationDetail);
                _operationDetailJob = jobs[_jobIndex];
                _operationIssues = false;
                _operationRootIndex = _operationIssueIndex = _detailOffset = 0;
                break;
            case "I": OpenInterrupted(); break;
            case "Y": OpenHexRecovery(); break;
            case "E": OpenRetainedEdits(); break;
            case "U" when jobs.Count > 0: OpenUndo(jobs[_jobIndex]); break;
            case "Enter":
                if (jobs.Count > 0 && jobs[_jobIndex].Decision is { } pending && !pending.Task.IsCompleted)
                {
                    // One live Decision page: a decision already open (under a second Operations) is returned to as
                    // it was, never opened twice (H-07).
                    if (IsLive(Page.Decision))
                    {
                        bool same = ReferenceEquals(_decision, pending);
                        UnwindTo(page => page == Page.Decision);
                        if (!same) _status = "Another job's decision is open. Answer it, or press Esc, then choose this one.";
                        break;
                    }
                    PushPage(Page.Decision);
                    _decision = pending;
                    _applyToAll = false;
                    _decisionAsking = false;
                    _decisionProblem = null;
                    _detailOffset = 0;
                }
                else _status = "This job is not waiting for a decision. D shows its details.";
                break;
        }
    }

    /// <summary>Operations' keys on the waiting questions' rows, above the jobs; true when the key was theirs.</summary>
    private bool QuestionRowKey(KeyChord key)
    {
        int count = _waitingQuestions.Count;
        int jobs = _jobs.Jobs.Count;
        if (count == 0) { _questionRow = -1; return false; }
        _questionRow = Math.Min(_questionRow, count - 1);
        if (_questionRow < 0)
        {
            // From the first job, Up and Home reach the questions; with no jobs, every move does.
            if (key.Key == "Home" || key.Key == "Up" && _jobIndex == 0 || jobs == 0 && key.Key is "Up" or "Down" or "End")
            {
                _questionRow = key.Key == "Up" ? count - 1 : 0;
                return true;
            }
            return false;
        }
        switch (key.Key)
        {
            case "Up": _questionRow = Math.Max(0, _questionRow - 1); return true;
            case "Home": _questionRow = 0; return true;
            case "Down":
                if (_questionRow < count - 1) _questionRow++;
                else if (jobs > 0) { _questionRow = -1; SelectJob(_jobs.Jobs, 0); }
                return true;
            case "End":
                if (jobs > 0) { _questionRow = -1; SelectJob(_jobs.Jobs, jobs - 1); }
                else _questionRow = count - 1;
                return true;
            case "Enter":
                OpenWaitingQuestion(_waitingQuestions[_questionRow]);
                _questionRow = Math.Min(_questionRow, _waitingQuestions.Count - 1);
                return true;
            case "P" or "C" or "D" or "U":
                _status = "That key acts on a job: this row is a server question, which Enter opens.";
                return true;
        }
        return false;
    }

    /// <summary>The operation detail page's own message row: G's pending check and why it did nothing.</summary>
    private string? _operationDetailMessage;

    private void OperationDetailKey(KeyChord key)
    {
        if (key != new KeyChord("G", KeyMods.None)) _operationDetailMessage = null;
        if (key.Mods != KeyMods.None || _operationDetailJob is not { } job) return;
        int count = _operationIssues ? job.IssueTotals.Retained : job.Request.Sources.Count;
        int index = _operationIssues ? _operationIssueIndex : _operationRootIndex;
        // The rows the page draws, so paging shows every root (L-55): a step one row longer skipped one each time.
        int page = OperationDetailListRows(job);
        switch (key.Key)
        {
            case "Escape": _operationDetailJob = null; PopEntry(); return;
            case "R": _operationIssues = false; _detailOffset = 0; return;
            case "I": _operationIssues = true; _detailOffset = 0; return;
            case "Up": index = Math.Max(0, index - 1); _detailOffset = 0; break;
            case "Down": index = Math.Min(Math.Max(0, count - 1), index + 1); _detailOffset = 0; break;
            case "Home": index = 0; _detailOffset = 0; break;
            case "End": index = Math.Max(0, count - 1); _detailOffset = 0; break;
            case "PageUp": index = Math.Max(0, index - page); _detailOffset = 0; break;
            case "PageDown": index = Math.Min(Math.Max(0, count - 1), index + page); _detailOffset = 0; break;
            case "Left": _detailOffset = Math.Max(0, _detailOffset - 1); break;
            case "Right": _detailOffset++; break;
            case "G" when _operationIssues && count > 0:
                GoToIssue(job.ReadIssues(Math.Clamp(index, 0, count - 1), 1).FirstOrDefault());
                return;
        }
        if (_operationIssues) _operationIssueIndex = index;
        else _operationRootIndex = index;
    }

    /// <summary>
    /// G on an issue opens its item's folder in the active panel with the item focused, such as the previous version a
    /// replacement kept (F8 then moves it to the Trash after its own review).
    /// </summary>
    private void GoToIssue(JobIssue? issue, bool pathChecked = false)
    {
        if (issue is null || string.IsNullOrEmpty(issue.Path) || !Path.IsPathFullyQualified(issue.Path) ||
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(issue.Path)) is not { Length: > 0 } folder)
        { _status = "This issue names no local item to go to."; return; }
        var location = Location.FileSystem(folder);
        // The folder's refusal stats its path: read off the loop, and G goes when it passes (review round 4, #7).
        if (!pathChecked)
        {
            // The detail page draws no status: its own row shows the pending check and its outcome (review round 5, #6).
            WhenPathAllowed(folder, PageAsNow(), () => GoToIssue(issue, pathChecked: true),
                problem: new(() => _operationDetailMessage, value => _operationDetailMessage = value));
            return;
        }
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(issue.Path));
        // G leaves for the panels: every page on the stack closes first, through its own close logic (H-07).
        if (!LeaveForPanels()) return;
        _operationDetailJob = null;
        NavigateActive(location, name);
        StatusEvidence("Opened " + TerminalText.PathEvidence(folder) + " at " + TerminalText.NameEvidence(name) +
            ". If it is not focused, it may be hidden or gone.");
    }

    /// <summary>
    /// R with apply-to-all on, where the reviewed replace deletes each old file: it asks for "replace" typed (M-44). A single
    /// conflict, which the page names, stays one key.
    /// </summary>
    private bool _decisionAsking;
    private string? _decisionProblem;

    /// <summary>Whether replacing this conflict's existing file deletes it (the reviewed replace, H-10), with no copy kept.</summary>
    private bool ReplaceDeletesOld(ConflictRequest conflict) =>
        conflict.CanReplace && !conflict.TypeMismatch && !conflict.SameItem &&
        _jobs.FileOperations.CanReplaceReviewed(conflict.DestinationPath);

    private void DecisionKey(KeyChord key, string? text)
    {
        if (_decision is not { } pending) return;
        if (_decisionAsking)
        {
            if (key == new KeyChord("Escape", KeyMods.None)) { _decisionAsking = false; _decisionProblem = null; _field.Set(""); return; }
            if (key != new KeyChord("Enter", KeyMods.None)) { if (Edit(key, text)) _decisionProblem = null; return; }
            if (!Typed(FieldText, "replace"))
            { _decisionProblem = TypeWordRefusal("replace", "replace this and every later conflict of this kind"); return; }
            _decisionAsking = false;
            _decisionProblem = null;
            _field.Set("");
            if (!CanAccept || !LocalCopyConflict.TryAnswer(pending, new(DecisionAction.Replace, _applyToAll))) return;
            _decision = null;
            PopEntry();
            return;
        }
        if (key.Mods != KeyMods.None) return;
        if (key.Key == "Escape") { _decision = null; PopEntry(); return; }
        if (key.Key == "PageUp") { _detailOffset = Math.Max(0, _detailOffset - 4); return; }
        if (key.Key == "PageDown") { _detailOffset += 4; return; }
        if (key.Key == "A" && (pending.Request is ConflictRequest or ErrorRequest ||
            pending.Request is ConfirmRequest { OffersApplyToAll: true }))
        {
            _applyToAll = !_applyToAll;
            return;
        }
        if (!CanAccept) return;
        DecisionAction? action = pending.Request switch
        {
            ConflictRequest conflict => key.Key switch
            {
                "Enter" or "S" => LocalCopyConflict.DefaultAction,
                "R" => DecisionAction.Replace,
                "K" => DecisionAction.KeepBothRenameIncoming,
                "E" when CanRenameReviewedExisting(pending, conflict) => DecisionAction.KeepBothRenameExisting,
                "C" => DecisionAction.CancelJob,
                _ => null,
            },
            ErrorRequest error => key.Key switch
            {
                "Enter" or "S" => DecisionAction.Skip,
                "R" when error.CanRetry => DecisionAction.Retry,
                "C" => DecisionAction.CancelJob,
                _ => null,
            },
            ConfirmRequest confirm => key.Key switch
            {
                "Enter" => confirm.Actions.Contains(confirm.InitialAction) ? confirm.InitialAction : DecisionAction.CancelJob,
                "R" => DecisionAction.Retry,
                "S" => DecisionAction.Skip,
                "P" => DecisionAction.Proceed,
                "F" => DecisionAction.FollowLink,
                "K" => DecisionAction.KeepSource,
                "J" => DecisionAction.CreateJunction,
                "C" => DecisionAction.CancelJob,
                _ => null,
            },
            _ => null,
        };
        if (action is not { } answer) return;
        if (pending.Request is ConflictRequest replaced && answer == DecisionAction.Replace && _applyToAll && ReplaceDeletesOld(replaced))
        {
            // Every later conflict of this kind is replaced too, each old file deleted: that needs the word (M-44).
            _decisionAsking = true;
            _decisionProblem = null;
            _field.Set("", 16);
            return;
        }
        if (pending.Request is ConflictRequest)
        {
            if (!LocalCopyConflict.TryAnswer(pending, new(answer, _applyToAll))) return;
        }
        else if (pending.Request is ErrorRequest)
        {
            if (!pending.TryResolve(new(answer, _applyToAll && answer == DecisionAction.Skip))) return;
        }
        else if (pending.Request is ConfirmRequest request)
        {
            if (!request.Actions.Contains(answer) ||
                !pending.TryResolve(new(answer, request.OffersApplyToAll && _applyToAll &&
                    answer is not DecisionAction.CancelJob))) return;
        }
        else return;
        _decision = null;
        PopEntry();
    }

    /// <summary>
    /// The newest journals that ended in the last day (at most five, read-only): a session ended by a signal or a lost
    /// terminal cancels its jobs cleanly, so after a restart nothing is interrupted, yet the person sees what ended and how.
    /// </summary>
    private static IReadOnlyList<string> RecentlyEnded(string journals)
    {
        var lines = new List<string>();
        try
        {
            var since = DateTime.UtcNow.AddDays(-1);
            foreach (var file in new DirectoryInfo(journals).EnumerateFiles("job-*.fcj")
                         .Where(file => file.LastWriteTimeUtc >= since).OrderByDescending(file => file.LastWriteTimeUtc).Take(5))
            {
                var records = JobJournal.ReadAll(file.FullName);
                var end = records.LastOrDefault(record => record.Type == "end");
                if (end is null) continue;
                string when = DateTime.TryParse(end.Get("time"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
                    ? time.ToLocalTime().ToString("MMM dd HH:mm", CultureInfo.InvariantCulture) : "earlier";
                string state = Enum.TryParse<JobState>(end.Get("state"), out var parsed) ? parsed.Describe() : end.Get("state") ?? "ended";
                // The job's own title names it (the third review saw only "Canceled  Stopping").
                string title = records.FirstOrDefault(record => record.Type == "begin")?.Get("title") ?? "Operation";
                string summary = end.Get("summary") is { Length: > 0 } said && said != "Stopping" ? " - " + said : "";
                lines.Add($"{when}  {state}  {title}{summary}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return lines;
    }

    /// <summary>
    /// After a session that ended by a signal (its jobs canceled cleanly) or was killed (its jobs left interrupted), the next
    /// one says so on its first screen instead of nothing (the third review), read-only and in the background.
    /// </summary>
    /// <summary>
    /// The first screen's word on earlier work. A journal's end does not say who canceled a job: a session that ended by
    /// a signal and an explicit Cancel both leave Canceled with "Stopping", so a job canceled in Operations was reported as
    /// stopped by an earlier session's end (RC rehearsal, 18 December 2026).
    /// </summary>
    internal static string EndedWorkNotice(int interrupted, int canceled) =>
        (interrupted > 0 ? $"{UiCount(interrupted)} interrupted job{(interrupted == 1 ? "" : "s")} found. " : "") +
        (canceled > 0 ? $"{UiCount(canceled)} job{(canceled == 1 ? " was" : "s were")} canceled in the last hour, by Cancel or as a session ended. " : "") +
        "F12 then I shows them.";

    private void NoticeEndedWork()
    {
        string journals = _paths.Journals;
        _ = Task.Run(() =>
        {
            int interrupted = 0, canceled = 0;
            try
            {
                interrupted = JournalRecovery.Scan(journals, prune: false).Count +
                    (OperatingSystem.IsWindows() ? WindowsPermissionJournalRecovery.Scan(journals).Count :
                        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? PermissionJournalRecovery.ScanUnix(journals).Count : 0);
                var since = DateTime.UtcNow.AddHours(-1);
                foreach (var file in new DirectoryInfo(journals).EnumerateFiles("job-*.fcj").Where(file => file.LastWriteTimeUtc >= since))
                    if (JobJournal.ReadAll(file.FullName).LastOrDefault(record => record.Type == "end") is { } end &&
                        end.Get("state") == nameof(JobState.Canceled) && end.Get("summary") == "Stopping")
                        canceled++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or System.Text.Json.JsonException) { return; }
            if (interrupted == 0 && canceled == 0) return;
            string notice = EndedWorkNotice(interrupted, canceled);
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                // After a status that may be evidence already, which stays as it is (H-17).
                AppendStatus(notice);
                Changed?.Invoke();
            });
        });
    }

    /// <summary>
    /// I in Operations: the Interrupted page above Operations, or the one already open, returned to as it was (H-07,
    /// M-41: Help over it no longer resets it).
    /// </summary>
    private void OpenInterrupted()
    {
        _cleanupOutcome = _cleanupRetained = null;
        if (UnwindTo(page => page is Page.Interrupted or Page.CleanupConfirm or Page.ArchiveRecovery)) return;
        PushPage(Page.Interrupted);
        ScanInterrupted();
    }

    /// <summary>Read the journals again for the Interrupted page, wherever it is on the stack.</summary>
    private void ScanInterrupted(string? message = null)
    {
        CancelPermissionCurrent();
        _cleanupAdmission?.Dispose();
        _cleanupAdmission = null;
        int generation = ++_interruptedGeneration;
        _interrupted = [];
        _recentlyEnded = [];
        _artifactPresence = [];
        _directoryPresence = [];
        _interruptedIndex = _artifactIndex = _detailOffset = 0;
        _interruptedMessage = message ?? "";
        _interruptedScan = InterruptedScan.Scanning;
        _interruptedScanProblem = "";
        _cleanupReview = null;
        _pendingCleanupReview = null;
        _cleanupJob = null;
        _cleanupBusy = false;
        var beforeScan = BeforeInterruptedScanForTests;
        _ = Task.Run(() =>
        {
            IReadOnlyList<InterruptedJob> results;
            CopyArtifactPresence[][] presence;
            CopyDirectoryPresence[][] directories;
            IReadOnlyList<string> ended;
            try
            {
                beforeScan?.Invoke();
                _paths.HeldJournals?.VerifyNamed();
                results = JournalRecovery.Scan(_paths.Journals, prune: false)
                    .Concat(OperatingSystem.IsWindows() ? WindowsPermissionJournalRecovery.Scan(_paths.Journals) :
                        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
                            ? PermissionJournalRecovery.ScanUnix(_paths.Journals) : [])
                    .OrderByDescending(job => job.CreatedUtc).ToArray();
                _paths.HeldJournals?.VerifyNamed();
                presence = results.Select(job => job.CopyArtifacts.Select(CopyArtifactObservation.Observe).ToArray()).ToArray();
                directories = results.Select(job => job.CopyDirectories.Select(CopyDirectoryObservation.Observe).ToArray()).ToArray();
                ended = RecentlyEnded(_paths.Journals);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                _owner.TryPost(() =>
                {
                    if (_disposed || !IsLive(Page.Interrupted) || generation != _interruptedGeneration) return;
                    _interruptedScan = InterruptedScan.Failed;
                    _interruptedScanProblem = ex.Message;
                    Changed?.Invoke();
                });
                return;
            }
            _owner.Post(() =>
            {
                if (_disposed || !IsLive(Page.Interrupted) || generation != _interruptedGeneration) return;
                _interruptedScan = InterruptedScan.Done;
                _interrupted = results;
                _recentlyEnded = ended;
                _artifactPresence = presence;
                _directoryPresence = directories;
                Changed?.Invoke();
            });
        });
    }

    /// <summary>The Interrupted page read again, then a cleanup's outcome in its own area (M-42).</summary>
    private void ShowCleanupOutcome(DirectCopyCleanupResult result)
    {
        ScanInterrupted();
        _cleanupOutcome = result.Message;
        _cleanupRetained = result.RetainedPath;
    }

    internal void ShowCleanupOutcomeForTests(DirectCopyCleanupResult result)
    {
        if (!IsLive(Page.Interrupted)) throw new InvalidOperationException("The Interrupted page is not open.");
        ShowCleanupOutcome(result);
        Changed?.Invoke();
    }

    private void InterruptedKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None || _cleanupBusy) return;
        // F3 shows a cleanup's outcome and kept path in full; navigation keeps it; any other key is the next action (M-42).
        if (key.Key == "F3" && _cleanupOutcome is { } outcome)
        {
            OpenFullNames("CLEANUP OUTCOME", _cleanupRetained is { } kept
                ? [TerminalText.Evidence(outcome), "Retained " + TerminalText.PathEvidence(kept)] : [TerminalText.Evidence(outcome)]);
            return;
        }
        if (key.Key is not ("Up" or "Down" or "Left" or "Right" or "PageUp" or "PageDown" or "Home" or "End"))
            _cleanupOutcome = _cleanupRetained = null;
        switch (key.Key)
        {
            case "Escape": CancelPermissionCurrent(); PopEntry(); break;
            case "Left": CancelPermissionCurrent(); _interruptedIndex = Math.Max(0, _interruptedIndex - 1); _artifactIndex = _detailOffset = 0; break;
            case "Right": CancelPermissionCurrent(); _interruptedIndex = Math.Min(Math.Max(0, _interrupted.Count - 1), _interruptedIndex + 1); _artifactIndex = _detailOffset = 0; break;
            case "Up": CancelPermissionCurrent(); _artifactIndex = Math.Max(0, _artifactIndex - 1); _detailOffset = 0; break;
            case "Down":
                CancelPermissionCurrent();
                var selected = _interrupted.ElementAtOrDefault(_interruptedIndex);
                int count = selected?.IsPermissions == true ? selected.Sources.Count : selected?.CopyArtifacts.Count ?? 0;
                _artifactIndex = Math.Min(Math.Max(0, count - 1), _artifactIndex + 1); _detailOffset = 0;
                break;
            case "PageUp": _detailOffset = Math.Max(0, _detailOffset - 4); break;
            case "PageDown": _detailOffset += 4; break;
            case "R": ReadPermissionCurrent(); break;
            case "C" when _interrupted.ElementAtOrDefault(_interruptedIndex)?.ArchiveTransactions.HasRecords == true:
                BeginArchiveRecoveryReview();
                break;
            case "C": BeginCleanupReview(); break;
        }
    }

    private void BeginCleanupReview()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            _interruptedMessage = "Native copy-artifact cleanup is unavailable on this system. Inspect the retained journal and path.";
            return;
        }
        // An empty list says nothing until the scan has finished (H-11).
        if (_interruptedScan == InterruptedScan.Scanning)
        {
            _interruptedMessage = "Wait for the scan to finish: the journals are still being read.";
            return;
        }
        if (_interruptedScan == InterruptedScan.Failed)
        {
            _interruptedMessage = "Nothing can be cleaned up: the scan failed. Esc, then I in Operations scans again.";
            return;
        }
        if (_interrupted.ElementAtOrDefault(_interruptedIndex) is not { } job ||
            job.CopyArtifacts.ElementAtOrDefault(_artifactIndex) is not { } receipt)
        {
            // Said, not silent (the third review): C had nothing to act on.
            _interruptedMessage = _interrupted.Count == 0
                ? "Nothing to clean up: no interrupted job is left."
                : "Nothing to clean up for this job: it recorded no partial copy.";
            return;
        }
        _cleanupBusy = true;
        _interruptedMessage = "Checking the recorded artifact and its parent" + TerminalGlyphs.Ellipsis;
        int generation = _interruptedGeneration;
        _cleanupTask = Task.Run(() =>
        {
            DirectCopyCleanupReview? review;
            PendingDirectCopyCleanupReview? pendingReview;
            JobManager.DirectCopyCleanupAdmission? admission = null;
            string? refusal = null;
            try
            {
                _paths.HeldJournals?.VerifyNamed();
                admission = _jobs.BeginDirectCopyCleanup(job, _paths.HeldJournals);
                pendingReview = job.CopyCleanupPending.Any(pending => pending.Artifact == receipt.Artifact)
                    ? admission.ReviewPending(receipt) : null;
                review = pendingReview is null && job.CopyCleanupPending.All(pending => pending.Artifact != receipt.Artifact)
                    ? admission.Review(receipt) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            { review = null; pendingReview = null; refusal = ex.Message; }
            if (review is null && pendingReview is null) { admission?.Dispose(); admission = null; }
            var held = admission;
            _owner.TryPost(() =>
            {
                if (_disposed || !IsLive(Page.Interrupted) || generation != _interruptedGeneration)
                { held?.Dispose(); return; }
                _cleanupBusy = false;
                if (review is null && pendingReview is null)
                    _interruptedMessage = refusal is not null ? "Cleanup is unavailable: " + refusal :
                        job.CopyCleanupPending.Any(pending => pending.Artifact == receipt.Artifact)
                        ? "The recorded private cleanup artifact no longer matches. Inspect its path and journal; no deletion was attempted."
                        : "Cleanup is unavailable: the artifact is complete, changed, or lacks qualified ownership evidence.";
                else
                {
                    _cleanupAdmission = held;
                    _cleanupReview = review;
                    _pendingCleanupReview = pendingReview;
                    _cleanupJob = job;
                    _cleanupProblem = null;
                    if (EntryOf(Page.Interrupted) is { } entry) { entry.Field.Set("", 16); entry.DetailOffset = 0; }
                    Become(Page.Interrupted, Page.CleanupConfirm);
                }
                Changed?.Invoke();
            }, () => held?.Dispose());
        });
    }

    /// <summary>Why Enter did not delete the artifact (the word was not typed), until the next edit.</summary>
    private string? _cleanupProblem;

    private void CleanupConfirmKey(KeyChord key, string? text)
    {
        if (_cleanupBusy) return;
        if (key == new KeyChord("Escape", KeyMods.None))
        {
            _cleanupAdmission?.Dispose();
            _cleanupAdmission = null;
            _cleanupProblem = null;
            _page = Page.Interrupted; _cleanupReview = null; _pendingCleanupReview = null; _cleanupJob = null;
            return;
        }
        // The page scrolls: its paths and checks can be longer than 60x18 shows (M-59).
        if (key == new KeyChord("PageUp", KeyMods.None)) { _detailOffset = Math.Max(0, _detailOffset - Math.Max(1, _detailRows - 1)); return; }
        if (key == new KeyChord("PageDown", KeyMods.None)) { _detailOffset += Math.Max(1, _detailRows - 1); return; }
        if (key != new KeyChord("Enter", KeyMods.None)) { if (Edit(key, text)) _cleanupProblem = null; return; }
        // The one rule for deleting without a recoverable copy: the verb typed, in any case, then Enter (M-44).
        if (!Typed(FieldText, "delete"))
        { _cleanupProblem = TypeWordRefusal("delete", "delete this exact incomplete artifact"); return; }
        if (_cleanupJob is null || (_cleanupReview is null && _pendingCleanupReview is null) || _cleanupAdmission is null) return;
        var review = _cleanupReview;
        var pendingReview = _pendingCleanupReview;
        var admission = _cleanupAdmission;
        _cleanupAdmission = null;
        _cleanupBusy = true;
        _cleanupTask = Task.Run(() =>
        {
            DirectCopyCleanupResult result;
            using (admission)
            {
                try
                {
                    _paths.HeldJournals?.VerifyNamed();
                    result = review is not null ? admission.Delete(review) : admission.Finish(pendingReview!);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                { result = new(false, "Cleanup was refused: " + ex.Message); }
            }
            // The completion screen must not appear while this process still owns the journal or account writer.
            _owner.TryPost(() =>
            {
                if (_disposed) return;
                // The outcome shows on the Interrupted page in place of the confirmation, wherever it is on the stack:
                // Help opened during D keeps showing until it closes (M-42, H-07).
                if (!Become(Page.CleanupConfirm, Page.Interrupted) && !IsLive(Page.Interrupted)) return;
                ShowCleanupOutcome(result);
                Changed?.Invoke();
            });
        });
    }

    /// <summary>
    /// F10 (or Ctrl+Q twice): quit at once when nothing runs, else the Quit overlay above the page it was asked from.
    /// Stay returns to that page as it was (M-58); a page's close logic runs only when FileCat really leaves it, at exit.
    /// </summary>
    private void OpenQuit()
    {
        if (VisiblePage == Page.Quit) return;
        // Said, not ignored (M-60): quitting waits for a cleanup check, a removal or a recovery to end, and the page in front
        // says so where it shows its own messages.
        if (_cleanupBusy || _archiveRecoveryBusy)
        {
            switch (VisiblePage)
            {
                case Page.Interrupted when _cleanupBusy: _interruptedMessage = "The cleanup check is running; quit after it ends."; break;
                case Page.CleanupConfirm when _cleanupBusy: _cleanupProblem = "The cleanup is removing the artifact; quit after it ends."; break;
                case Page.ArchiveRecovery when _archiveRecoveryBusy: _archiveRecoveryMessage = "The archive recovery is running; quit after it ends."; break;
                default: _status = _cleanupBusy ? "A copy cleanup is running; quit after it ends." : "An archive recovery is running; quit after it ends."; break;
            }
            return;
        }
        if (_hex is { } hex)
        {
            if (hex.Busy) { hex.Message = "A hex save or recovery is finishing. Wait for its result before quitting."; return; }
            if (hex.Editor.DirtyBytes > 0 || hex.Interrupted is not null || hex.JournalPath is not null)
            {
                // Unsaved hex changes are reviewed before quitting, on the hex editor's own page.
                if (!UnwindTo(IsHexPage)) { _status = "Save or leave the hex editor before quitting."; return; }
                if (!IsHexPage(VisiblePage)) return;
                _hexQuitAfterClose = true;
                _page = Page.HexExitReview;
                return;
            }
        }
        if (_hexRecovery is { Busy: true }) { _status = "Hex recovery is finishing; wait for its result before quitting."; return; }
        if (HasActiveWork) PushOverlay(Page.Quit);
        else StopRequested?.Invoke();
    }

    private static bool IsHexPage(Page page) => page is Page.HexEdit or Page.HexValue or Page.HexValueReview or Page.HexGoTo or
        Page.HexSaveReview or Page.HexSaveAs or Page.HexSaveAsReview or Page.HexSaving or Page.HexInterrupted or Page.HexExitReview;

    /// <summary>What a key that would start new work says while FileCat waits to quit (L-61): it no longer does nothing.</summary>
    private const string ExitPendingWords = "FileCat quits once its work is done, so nothing new starts. F10, then Enter keeps it open.";

    /// <summary>
    /// Whether FileCat waits to quit when idle (Quit's W): then a command that would start new work says why it does not
    /// (L-61) and the caller returns.
    /// </summary>
    private bool ExitPending()
    {
        if (!_exitWhenIdle) return false;
        _status = ExitPendingWords;
        return true;
    }

    private void QuitKey(KeyChord key)
    {
        if (key.Mods != KeyMods.None) return;
        // Once W asked to quit when idle, Quit offers the way back (L-61): Enter (or S) keeps FileCat open, Esc leaves it
        // waiting to quit, C cancels the jobs as before.
        if (_exitWhenIdle)
        {
            if (key.Key is "Enter" or "S")
            {
                _exitWhenIdle = false;
                PopEntry();
                _status = "FileCat stays open; the jobs go on.";
                return;
            }
            if (key.Key == "Escape") { PopEntry(); return; }
            if (key.Key != "C") return;
        }
        // Stay returns to the page Quit was asked from, as it was (M-58); leaving happens only with W or C.
        if (key.Key is "Escape" or "Enter") { PopEntry(); return; }
        if (key.Key is not ("W" or "C")) return;
        _exitWhenIdle = true;
        // Operations opens above the page Quit was opened from (H-07).
        PopEntry();
        OpenOperations();
        // What the panels said (the Ctrl+Q prompt, a job accepted) does not belong under the jobs being waited for.
        _status = key.Key == "C" ? "Canceling jobs; an active private-file action finishes before FileCat quits."
            : "FileCat quits when jobs and private-file actions finish.";
        if (key.Key == "C")
        {
            _jobs.CancelActiveWork();
            if (_remoteEdit?.Stage is RemoteEditStage.Preparing or RemoteEditStage.ReadingWorking or
                RemoteEditStage.ReadingServer or RemoteEditStage.Capturing)
                _remoteEdit.Stop.Cancel();
            if (_archiveEdit?.Stage is ArchiveEditStage.Preparing or ArchiveEditStage.ReadingWorking or
                ArchiveEditStage.ReadingArchive or ArchiveEditStage.Capturing)
                _archiveEdit.Stop.Cancel();
        }
        Update();
    }

    private void HelpKey(KeyChord key, string? text)
    {
        // / finds text in the atlas forward and ? backward, in every mode (M-49, M-47); n goes on the way the search went and N
        // the other way, as in the viewer and less. The field is Help's own.
        if (_helpSearching)
        {
            if (key == new KeyChord("Escape", KeyMods.None)) { _helpSearching = false; return; }
            if (key == new KeyChord("Enter", KeyMods.None))
            {
                _helpSearching = false;
                if (_helpField.Text.Length > 0)
                {
                    _helpPattern = _helpField.Text;
                    _helpSearchBackward = _helpPromptBackward;
                    FindInHelp(forward: !_helpSearchBackward, inclusive: true);
                }
                return;
            }
            _helpField.Edit(key, text);
            return;
        }
        bool slash = key == new KeyChord("/", KeyMods.None) || TerminalInput.Produces(key, text, "/");
        if (slash || TerminalInput.Produces(key, text, "?"))
        {
            _helpSearching = true;
            _helpPromptBackward = !slash;
            _helpField.Set("", 128);
            _helpMessage = null;
            return;
        }
        if (TerminalInput.TypesLetter(key, text, 'n')) { FindInHelp(forward: !_helpSearchBackward, inclusive: false); return; }
        if (TerminalInput.TypesLetter(key, text, 'N')) { FindInHelp(forward: _helpSearchBackward, inclusive: false); return; }
        // Help's command letters, K and T, take either case (L-31); n and N keep theirs.
        if (key.Mods == KeyMods.Shift && key.Key is "K" or "T") key = new KeyChord(key.Key, KeyMods.None);
        if (key.Mods != KeyMods.None) return;
        if (HelpReadabilityEnabled && (key.Key switch
            {
                "1" => "PANELS",
                "2" => "REVIEWED TRANSFERS",
                "3" => "VIEWER",
                "4" => "INSPECT & ACT",
                "5" => "OPERATIONS & RECOVERY",
                _ => null,
            }) is { } topic)
        {
            _helpOpenAt = topic;
            _helpMessage = null;
            _helpFoundLine = -1;
            return;
        }
        // Scrolling gives the position line back to the search's message.
        if (key.Key is "Up" or "Down" or "PageUp" or "PageDown" or "Left" or "Right" or "Home" or "End") _helpMessage = null;
        switch (key.Key)
        {
            case "Escape" or "Enter": CloseHelp(); break;
            case "Up": _helpOffset = Math.Max(0, _helpOffset - 1); break;
            case "Down": _helpOffset++; break;
            case "PageUp": _helpOffset = Math.Max(0, _helpOffset - Math.Max(1, _height - 7)); break;
            case "PageDown": _helpOffset += Math.Max(1, _height - 7); break;
            case "Left":
                int previous = Array.FindLastIndex(_helpSections, section => section.Offset < _helpOffset);
                _helpOffset = previous < 0 ? 0 : _helpSections[previous].Offset;
                break;
            case "Right":
                int next = Array.FindIndex(_helpSections, section => section.Offset > _helpOffset);
                if (next >= 0) _helpOffset = _helpSections[next].Offset;
                break;
            case "Home": _helpOffset = 0; break;
            case "End": _helpOffset = int.MaxValue; break;
            case "K": OpenKeyCapture(); break;
            case "T": OpenThemePicker(); break;
        }
    }

    /// <summary>
    /// Help closes onto the page it covered, as that page is now: what finished meanwhile was already applied to it (H-07),
    /// so nothing is reset or read again (M-41).
    /// </summary>
    private void CloseHelp()
    {
        if (VisiblePage != Page.Help) return;
        PopEntry();
        if (VisiblePage == Page.DiskUsage && _usage is { ExportWhenReady: true, Building: 0 } run)
        { run.ExportWhenReady = false; OpenDiskUsageExport(run); }
    }

    /// <summary>
    /// A review asked for while its folder was being listed again: it would capture a listing about to be replaced, and
    /// expire at once (the third review's N3, in a folder something keeps writing to). It opens once that listing settles.
    /// </summary>
    private Action? _openWhenListed;

    private bool WaitForListing(Action open)
    {
        if (Active.State != ListingState.Loading && !Active.IsRefreshing) return false;
        _openWhenListed = open;
        _status = "Waiting for the folder's listing to settle" + TerminalGlyphs.Ellipsis;
        return true;
    }

    private void PanelChanged(int panel, ListingModel source, ListingChange change)
    {
        if (_disposed || !ReferenceEquals(_panels[panel], source)) return;
        if (panel == _active && (change & (ListingChange.State | ListingChange.RefreshComplete)) != 0)
        {
            var listing = _panels[panel];
            if (listing.State != ListingState.Loading && !listing.IsRefreshing && ReferenceEquals(_recoverySearchListing, listing))
            {
                _recoverySearchListing = null;
                StatusEvidence(listing.State == ListingState.Failed
                    ? "The search stopped: " + TerminalText.Evidence(ShortListingError(listing.Error))
                    : RecoverySearchDone(listing));
            }
            if (listing.State != ListingState.Loading && !listing.IsRefreshing && _openWhenListed is { } open && _page == Page.Panels &&
                !Covered)
            {
                _openWhenListed = null;
                _status = "";
                open();
            }
            if (listing.State != ListingState.Loading && !listing.IsRefreshing)
            {
                if (_activeMonitor is { } monitor)
                    monitor.MinInterval = TimeSpan.FromMilliseconds(Math.Clamp(
                        listing.LastLoadDuration.TotalMilliseconds * 3, 300, 10_000));
                if (_folderDirty)
                {
                    _folderDirty = false;
                    if (_activeMonitor is { } active) active.Again();
                    else _owner.Post(() => { if (!_disposed && panel == _active) RefreshWhenShown(listing); });
                }
            }
        }
        Changed?.Invoke();
    }

    private void StopWatchingActivePanel()
    {
        _watchGeneration++;
        _folderDirty = false;
        _activeMonitor?.Dispose();
        _activeMonitor = null;
        _activePoller?.Dispose();
        _activePoller = null;
    }

    private void WatchActivePanel()
    {
        StopWatchingActivePanel();
        if (Active.Location is not { IsFileSystem: true } location) return;
        int generation = _watchGeneration, panel = _active;
        var beforeWatch = TerminalLocalFacts.ChangeStamp(location.Path);
        _ = Task.Run(() => new ChangeMonitor(location.Path, () =>
                _owner.TryPost(() => OnFolderChanged(panel, location, generation))))
            .ContinueWith(task =>
            {
                if (!task.IsCompletedSuccessfully) return;
                var monitor = task.Result;
                if (!_owner.TryPost(() =>
                {
                    if (_disposed || generation != _watchGeneration || panel != _active ||
                        _panels[panel].Location != location)
                    {
                        monitor.Dispose();
                        return;
                    }
                    if (monitor.IsActive)
                    {
                        _activeMonitor = monitor;
                        monitor.MinInterval = TimeSpan.FromMilliseconds(Math.Clamp(
                            Active.LastLoadDuration.TotalMilliseconds * 3, 300, 10_000));
                    }
                    else
                    {
                        monitor.Dispose();
                        _activePoller = new FolderPoller(location.Path, () =>
                            _owner.TryPost(() => OnFolderChanged(panel, location, generation)), TimeSpan.FromSeconds(3));
                        _status = "Folder watch unavailable; checking the active location every 3 seconds.";
                    }
                    // Reconcile only an actual change in the setup gap. An unconditional refresh here can
                    // invalidate an F5 review captured just as the first watch comes online.
                    if (!Equals(beforeWatch, TerminalLocalFacts.ChangeStamp(location.Path)))
                        OnFolderChanged(panel, location, generation);
                }, monitor.Dispose)) monitor.Dispose();
            }, TaskScheduler.Default);
    }

    private void OnFolderChanged(int panel, Location location, int generation)
    {
        if (_disposed || panel != _active || generation != _watchGeneration || _panels[panel].Location != location) return;
        RefreshWhenShown(_panels[panel]);
    }

    /// <summary>
    /// Listings whose automatic refresh (the folder watch, a finished job) waits until the panels are shown again. While
    /// any other page is open the panels are hidden, and a review is bound to the listing it captured: a refresh caused
    /// by an unrelated change in the folder (a log being written) expired it, so F8 did nothing and F2 and F5 stayed
    /// blocked (the third review's N3). The reviewed items stay bound to their identities, which the job checks again
    /// before it changes anything.
    /// </summary>
    private readonly HashSet<ListingModel> _deferredRefresh = new(ReferenceEqualityComparer.Instance);

    /// <summary>A page bound to what the panels listed when it opened: a review, its capture, a compare, a checksum run.</summary>
    private bool PanelsHeldByPage => IsLive(PanelsHolder);

    private static bool PanelsHolder(Page page) => page is Page.Capturing or Page.Review or Page.DeleteReview or Page.PackReview or Page.ArchiveFolder or Page.ArchiveDelete or Page.ArchiveAdd or Page.RemoteMutationReview or Page.RemoteTransferReview or Page.MtpRenameReview or Page.MtpDeleteReview or Page.BulkRename or Page.LinkReview or Page.FileDiff or
        Page.SyncReview or Page.ExtractReview or Page.UndoReview or Page.Comparing or Page.CompareForm or Page.Checksums;

    private void RefreshWhenShown(ListingModel listing)
    {
        if (_disposed || listing.IsDisposed) return;
        if (PanelsHeldByPage)
        {
            _deferredRefresh.Add(listing);
            return;
        }
        if (listing.State != ListingState.Loading && !listing.IsRefreshing) listing.Refresh();
        else if (ReferenceEquals(listing, Active)) _folderDirty = true;
    }

    /// <summary>Apply the refreshes that waited for the panels, once they are shown again.</summary>
    private void FlushDeferredRefreshes()
    {
        if (_disposed || PanelsHeldByPage || _deferredRefresh.Count == 0) return;
        var waiting = _deferredRefresh.ToArray();
        _deferredRefresh.Clear();
        foreach (var listing in waiting)
            if (AllTabs.Any(tab => ReferenceEquals(tab.Listing, listing))) RefreshWhenShown(listing);
        Changed?.Invoke();
    }

    private void Update()
    {
        if (_disposed) return;
        while (_admissionRolledBack.TryDequeue(out var rolledBack))
        {
            _origins.TryRemove(rolledBack, out _);
            _referenceMoveOrigins.TryRemove(rolledBack, out _);
        }
        while (_finished.TryDequeue(out var job))
        {
            ClipboardJobFinished(job);
            if (job.Kind == JobKind.Permissions)
                foreach (var tab in AllTabs)
                    if (job.Request.Sources.Any(source => source.Parent == tab.Listing.Location))
                        RefreshWhenShown(tab.Listing);
            if (job.Kind == JobKind.Undo)
                foreach (var tab in AllTabs)
                    if (tab.Listing.State is ListingState.Complete or ListingState.Failed) RefreshWhenShown(tab.Listing);
            try
            {
                if (_origins.TryRemove(job, out var origin))
                {
                    if (ResultSetProvider.IsResultSet(origin.Location)) FollowMovedResultReferences(job, origin.Location);
                    if (!origin.Listing.IsDisposed && origin.Listing.Location == origin.Location &&
                        origin.Listing.MarkRevision == origin.MarkRevision)
                        origin.Listing.MarkItems(job.Request.Sources, job.CompletedRootIndices, false);
                    foreach (var tab in AllTabs)
                        if (tab.Listing.Location == job.Request.Destination || tab.Listing.Location == origin.Location)
                            RefreshWhenShown(tab.Listing);
                }
                else if (job.Request.Destination is { } destination)
                    foreach (var tab in AllTabs)
                        if (tab.Listing.Location == destination) RefreshWhenShown(tab.Listing);
                if (_referenceMoveOrigins.TryRemove(job, out var resultOrigin))
                    FollowMovedResultReferences(job, resultOrigin);
                // FitNote's note is evidence already (H-17).
                if (job.Kind == JobKind.Permissions && job.ReadIssues(0, 1).FirstOrDefault() is { } permissionIssue)
                    StatusEvidence($"{job.ShortId} permissions: {FitNote(permissionIssue.Message)} F12 shows the receipt.");
                else _status = job.Kind == JobKind.Permissions && job.PermissionResults.Count > 0
                    ? $"{job.ShortId} permissions: {FileCat.Core.Permissions.PermissionWords.Verdict(job.PermissionResults[0].Verdict)}. F12 shows the receipt."
                    : $"{job.ShortId} {job.State.Describe()} - {job.Summary}";
            }
            finally
            {
                if (job.Request.Sources is SelectionSnapshot { Count: > JobJournal.HeaderSampleSize } snapshot)
                    try
                    {
                        _rootEvidence[job] = TerminalRootEvidence.Start(snapshot, _paths.Scratch,
                            _jobs.BeginDirectMutation, () => _owner.TryPost(() => Changed?.Invoke()));
                    }
                    catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException)
                    { _status = "Source-name receipt unavailable: " + ex.Message; }
                ItemSources.Release(job.Request.Sources);
            }
        }
        while (_retired.TryDequeue(out var retired))
        {
            _operationProgress.Remove(retired);
            if (_rootEvidence.Remove(retired, out var evidence)) evidence.Dispose();
        }
        if (_exitWhenIdle && !HasActiveWork) StopRequested?.Invoke();
        Changed?.Invoke();
    }

    internal void CancelAndDrain()
    {
        _jobs.CancelActiveWork();
        // The foreground host has released its display. The paths owner outlives worker retirement.
        while (_jobs.HasActiveWork || _cleanupTask is { IsCompleted: false } ||
            _archiveRecoveryTask is { IsCompleted: false }) Thread.Sleep(20);
    }

    internal void ForegroundLost()
    {
        lock (_admission)
        {
            if (_foregroundLost) return;
            _foregroundLost = true;
        }
        _jobs.CancelActiveWork();
        _remote?.Interaction.Dispose();
        _owner.Post(() => { if (!_disposed) StopRequested?.Invoke(); });
    }

    internal void ForegroundResumed()
    {
        if (_disposed || _foregroundLost) return;
        _status = "Resumed from the shell; rechecking the active folder.";
        Active.Refresh();
        Changed?.Invoke();
    }

    /// <summary>The host opened a fresh screen after an internal error; jobs, decisions and panels are this session's.</summary>
    internal void ScreenRestarted(Exception error)
    {
        if (_disposed) return;
        string where = error.TargetSite is { } site ? $" in {site.DeclaringType?.Name}.{site.Name}" : "";
        _status = $"The screen restarted after an internal {error.GetType().Name}{where}; jobs and pending decisions were kept.";
        Active.Refresh();
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        FinishRemoteQuestion(null);
        // Every waiting question too: what waits on one (a listing, a remote edit's task) must not hold the teardown.
        CancelWaitingQuestions();
        CloseRemoteMutation();
        CloseRemoteTransfer();
        CloseRemoteEdit();
        CloseArchiveEdit();
        CloseArchiveFolder();
        CloseArchiveDelete();
        CloseArchiveAdd();
        DrainArchiveRecoveryReview();
        CloseRetainedEdits();
        CancelArchiveRead(goBack: false);
        ClosePackReview();
        StopWatchingActivePanel();
        CancelPanelFind();
        CancelPanelJump();
        CancelCapture();
        CloseReview();
        CloseDeleteReview();
        CloseUndo();
        CloseViewer();
        DrainAndCloseHexEditor();
        DrainAndCloseHexRecovery();
        DisposeSearch();
        _workingSetStore?.Dispose();
        _history.Flush(TimeSpan.FromSeconds(2));
        DisposeChecksums();
        DisposeDiskUsage();
        StopFolderSizes(null);
        DrainDiskUsageExport();
        CancelHiddenData();
        DisposeCompare();
        CloseFileDiff();
        DisposeSync();
        ClearClipboard();
        ClosePermissionMode();
        CloseLinuxAcl();
        CloseDarwinAcl();
        CloseWindowsPermissionInspection();
        CloseRegistryDeleteValue();
        CloseRegistryDeleteKey();
        CloseRegistryNewValue();
        CloseRegistryEditValue();
        CloseRegistryRenameValue();
        CloseRegistryRenameKey();
        CloseRegistryCopyValue();
        CloseRegistryCopyKey();
        CloseRegistryCreate();
        CancelPermissionCurrent();
        CancelAndDrain();
        DrainRemoteEditTasks();
        DrainRemoteEditAcknowledgments();
        DrainArchiveEditTasks();
        DrainArchiveEditAcknowledgments();
        DrainArchiveFolderTasks();
        DrainArchiveDeleteTasks();
        DrainArchiveAddTasks();
        CancelWork(_mtpCreateStop);
        _mtpCreateStop?.Dispose();
        _mtpCreateStop = null;
        CancelWork(_mtpUploadStop);
        _mtpUploadStop?.Dispose();
        _mtpUploadStop = null;
        CancelWork(_mtpRenameStop);
        _mtpRenameStop?.Dispose();
        _mtpRenameStop = null;
        CancelWork(_mtpDeleteStop);
        _mtpDeleteStop?.Dispose();
        _mtpDeleteStop = null;
        _remote?.Dispose();
        _mtp?.CloseAll();
        _recovery.CloseAll();
        // A live disk's readers closed with the scans above, and one held while root's census was asked closes here: the
        // machine-wide exclusive scan ends with the session.
        _deviceScanView = null;
        Interlocked.Exchange(ref _deviceScanHeld, null)?.Dispose();
        Interlocked.Exchange(ref _deviceScanHold, null)?.Dispose();
        _cleanupAdmission?.Dispose();
        _cleanupAdmission = null;
        foreach (var evidence in _rootEvidence.Values) evidence.Dispose();
        _rootEvidence.Clear();
        _operationProgress.Clear();
        foreach (var job in _origins.Keys) ItemSources.Release(job.Request.Sources);
        foreach (var tab in AllTabs) { tab.CloseArchiveViews(); tab.Listing.Dispose(); }
        RemoveArchiveSpool();
        _io.Dispose();
        if (!Task.WhenAll(AllTabs.Select(tab => tab.Listing.Retirement)).Wait(TimeSpan.FromSeconds(2)))
            throw new TimeoutException("Listing workers did not release their session scratch before exit.");
    }
}
