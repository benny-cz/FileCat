using FileCat.Core.Commands;
using FileCat.Core.Diagnostics;
using FileCat.Core.FileSystem;
using FileCat.Core.Listing;
using FileCat.Core.Permissions;
using FileCat.Core.Platform;
using FileCat.Core.Resources;
using FileCat.Core.State;
using FileCat.Core.Threading;
using FileCat.Recovery.Unix;

namespace FileCat.App.Services;

/// <summary>
/// The single composition root (plan §6.1): explicit construction, no service locator inside core code.
/// View models receive this object; Core types receive only what they need.
/// </summary>
public sealed class AppServices : IDisposable
{
    private AppServices(AppPaths paths, Remote.Sftp.ISftpConnector? sftpConnector = null, Core.Archives.ArchiveJobBackends? archiveBackends = null,
        Func<AppPaths,IFileSystemOperations,Core.Edit.EditSessionStore>? editSessionFactory = null, IOwnership? ownershipOverride = null,
        int metadataCacheSize = 50_000, Func<long>? metadataClock = null, IStorageTransforms? storageTransforms = null,
        FileCat.Platform.Windows.AdministratorTransferRegistry? administratorRegistry = null, bool qualifyNativeArm64Storage = false,
        IPermissionService? permissionService = null, LinuxPermissionBroker? linuxPermissionBroker = null, bool? elevatedOrRoot = null,
        AccountMutationCoordinator? mutationCoordinator = null)
    {
        Paths = paths;
        _mutationCoordinator = mutationCoordinator;
        AppLog.Initialize(paths.LogDirectory);
        StateLoadStatus settingsStatus;
        // An administrator window, or root (I655), loads the defaults through JsonFileStore and keeps no settings writer.
        if (OperatingSystem.IsWindows() && !ProcessAuthority.IsElevatedOrRoot)
        {
            _windowsSettings = new WindowsSettingsFile(paths.SettingsFile);
            Settings = _windowsSettings.Load(out settingsStatus);
        }
        else
        {
            _sharedSettings = new(paths.SettingsFile, StateJsonContext.Default.AppSettings,
                AppSettings.CurrentSchema, () => new AppSettings(), "settings");
            Settings = _sharedSettings.Load(out settingsStatus);
        }
        SettingsStatus = settingsStatus;
        var appearanceResult = AppearanceCustomizationPolicy.Validate(Settings.Appearance, out string appearanceProblem);
        if (appearanceResult != AppearanceValidationResult.Valid)
        {
            // A hand-edited but parseable appearance must not reach Avalonia's Color.Parse, a glob matcher or a font
            // constructor. Keep the primary bytes untouched. Its last valid backup supplies appearance where possible.
            var backup = JsonFileStore.Load(paths.SettingsFile + ".bak", StateJsonContext.Default.AppSettings,
                AppSettings.CurrentSchema, () => new AppSettings(), out _);
            Settings.Appearance = AppearanceCustomizationPolicy.Validate(backup.Appearance, out _) == AppearanceValidationResult.Valid
                ? backup.Appearance : new AppearanceCustomization();
            SettingsStatus = appearanceResult == AppearanceValidationResult.NewerSchema
                ? StateLoadStatus.NewerSchemaReadOnly : StateLoadStatus.UnavailableReadOnly;
            AppearanceWarning = appearanceProblem;
        }
        if (OperatingSystem.IsWindows())
        {
            try
            {
                AdministratorTransfers = AdministratorTransferPreferences.ForProfile(paths, administratorRegistry);
                if (AdministratorTransfers is { } store)
                {
                    var snapshot = store.ReadSnapshot();
                    try { store.LoadAppearance(Settings, snapshot); }
                    catch (Exception ex) when (AdministratorTransferPreferences.IsStoreFailure(ex))
                    {
                        AdministratorTransferWarning = "Could not load remembered appearance. " + ex.Message;
                    }
                    try { RememberedAdministratorWorkspace = store.LoadWorkspace(snapshot); }
                    catch (Exception ex) when (AdministratorTransferPreferences.IsStoreFailure(ex))
                    {
                        AdministratorWorkspaceWarning = "Could not load the remembered workspace. " + ex.Message;
                    }
                }
            }
            catch (Exception ex) when (AdministratorTransferPreferences.IsStoreFailure(ex))
            {
                AdministratorTransferWarning = "Could not load remembered transfers. " + ex.Message;
            }
        }
        Settings.Terminal.Upgrade();
        DialogSizeMemory.Normalize(Settings);
        DialogSizes = new(Settings, SaveSettings);
        _sharedHistory = new(paths.HistoryFile, StateJsonContext.Default.HistoryState,
            HistoryState.CurrentSchema, () => new HistoryState(), "history");
        History = _sharedHistory.Load(out var historyStatus);
        HistoryStatus = historyStatus;
        History.Folders?.RemoveAll(entry => entry?.Location?.Scheme == Schemes.AnalysisFolder);
        History.Files?.RemoveAll(entry => entry?.Location?.Scheme == Schemes.AnalysisFolder);
        History.Bookmarks?.RemoveAll(entry => entry?.Location?.Scheme == Schemes.AnalysisFolder);
        AppLog.DiagnosticMode = Settings.DiagnosticMode;
        Core.Content.PageCacheBudget.Shared.LimitBytes = Math.Clamp(Settings.ContentCacheMiB, 4, 4096) * 1024L * 1024;

        Io = new DeviceIoScheduler();
        Io.HealthChanged += (device, health) => FileCatEventSource.Log.DeviceHealth(device, health.ToString());
        AnalysisProtection = new(paths, Io);
        Ui = AvaloniaUiDispatcher.Instance;
        AnalysisSavedReferences = new(Ui);
        AnalysisHistory = new(this);
        Commands = CommandRegistry.CreateDefault(CommandTranslations.Load(Path.Combine(AppContext.BaseDirectory, "lang"), System.Globalization.CultureInfo.CurrentUICulture));
        Keymap = new Keymap(Commands, Settings.KeyBindings);
        foreach (var c in Keymap.Conflicts) AppLog.Warn("Key binding: " + c);
        Icons = new IconProvider();
        Platform = PlatformFactory.Create();
        Permissions = permissionService ?? (OperatingSystem.IsWindows() ? new FileCat.Platform.Windows.Permissions.WindowsPermissionService(
                qualifySmbReads: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_SMB_PERMISSIONS") == "1",
                qualifyRefsReads: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_REFS_PERMISSIONS") == "1",
                qualifyAccessEstimates: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_ESTIMATE") == "1",
                qualifyNativePropagation: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_PROPAGATION") == "1",
                qualifyInheritanceChanges: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_INHERITANCE") == "1",
                qualifyFileTrees: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_FILE_TREE") == "1",
                qualifyFolderOnly: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_FOLDER_ONLY") == "1",
                qualifyAclResets: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_RESET") == "1",
                qualifyFolderTrees: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_FOLDER_TREE") == "1",
                qualifyVolumeRootWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_ACL_VOLUME_ROOT") == "1",
                qualifyRemovableReads: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_REMOVABLE_PERMISSIONS") == "1",
                qualifyRemovableWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_REMOVABLE_WRITES") == "1",
                qualifyRefsWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_WINDOWS_REFS_WRITES") == "1")
            : OperatingSystem.IsLinux() ? new LinuxPermissionService(
                // Each L2 lane stays off until its write and interaction gates pass; these switches let qualification runs
                // exercise them in the real App, as the Windows switches above do.
                qualifyDefaultWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_DEFAULT_ACL") == "1",
                qualifyAccessChecks: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_ACCESS_CHECK") == "1",
                qualifyGroupWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_GROUP") == "1",
                qualifyModeTrees: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_MODE_TREE") == "1",
                qualifyAclResets: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_ACL_RESET") == "1",
                qualifyAdditionalFileSystems: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_XFS_BTRFS") == "1",
                qualifyMountProjections: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_LINUX_MOUNT_PERMISSIONS") == "1")
            : OperatingSystem.IsMacOS() ? new DarwinPermissionService(
                // The D1 and D2 routes stay off in the product until G-MAC and G-PKG pass; as on Windows and Linux, these
                // switches let qualification runs exercise them in the real App, for example under VoiceOver.
                qualifyParentWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_PARENT_WRITES") == "1",
                qualifyDescriptorWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_DESCRIPTOR_WRITES") == "1",
                qualifyProtectionWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_PROTECTION") == "1",
                qualifyAclWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_ACL") == "1",
                qualifyGroupWrites: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_GROUP") == "1",
                qualifyAccessChecks: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_ACCESS_CHECK") == "1",
                qualifyModeTrees: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_MODE_TREE") == "1",
                qualifyAclTrees: Environment.GetEnvironmentVariable("FILECAT_QUALIFY_MAC_ACL_TREE") == "1")
            : new NoPermissionService());
        LinuxBroker = linuxPermissionBroker ?? LinuxPermissionBroker.ForInstalledFileCat();
        Shell = Platform.Shell;
        CloudSyncRoots = Shell.CloudSyncRoots;
        Providers = new ProviderRegistry();
        Platform.RegisterProviders(Providers);
        Core.Metadata.BuiltInFields.HiddenDataSource = Platform.HiddenData;
        if (Providers.IsRegistered(Schemes.Network))
        {
            var networkRoot = new Location(Schemes.Network, string.Empty);
            if (OperatingSystem.IsWindows() && Providers.For(networkRoot) is FileCat.Platform.Windows.NetworkShareProvider network) network.KnownServers = KnownNetworkServers;
            else if (Providers.For(networkRoot) is Core.Network.UnixNetworkProvider unixNetwork) unixNetwork.KnownServers = KnownNetworkServers;
        }
        ResultSets = new Core.Search.ResultSetProvider(Providers, Platform.FileOperations);
        Providers.Register(ResultSets);
        Providers.Register(AnalysisPanelFolders);
        WorkingSets = new Core.Search.WorkingSets(paths.WorkingSetsFile, ResultSets, mutationCoordinator);
        WorkingSets.SaveFailed += ex => ReportSaveFailure("working sets", ex);
        // Provider caches identify the actual local source, including a final symlink target.
        string? ArchiveIdentity(string path) => Platform.FileOperations.GetFileIdentity(Platform.FileOperations.GetFinalPath(path) ?? path);
        static string? OpenedArchiveIdentity(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
        {
            try { return FileCat.Platform.Windows.ProtectedHexFile.Identity(handle).ToString(); }
            catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return null; }
        }
        Zip = new Core.Archives.ZipProvider(paths.TempDirectory) { GetSourceIdentity = ArchiveIdentity, GetOpenedSourceIdentity = OpenedArchiveIdentity };
        Providers.Register(Zip);
        // Read-only TAR, 7z, RAR, compressed files, and disc images (P8); archives of either kind nest in the other.
        Archives = new FileCat.Archives.ArchiveProvider(paths.TempDirectory, Providers) { GetSourceIdentity = ArchiveIdentity, GetOpenedSourceIdentity = OpenedArchiveIdentity };
        Providers.Register(Archives);
        // Files staged for dragging out of archives are taken by other programs long before a day passes; members spooled
        // for viewing that a crash left behind (Linux, macOS) go after a day as well. Not when elevated or root (I645).
        StartupSweep = SweepTemporaryFolders(paths, elevatedOrRoot ?? Shell.IsElevated, mutationCoordinator);
        // Deleted items of disk images, read-only (P10).
        Recovery = new FileCat.Recovery.RecoveryProvider { GetSourceIdentity = ArchiveIdentity, GetOpenedSourceIdentity = OpenedArchiveIdentity };
        if (OperatingSystem.IsWindows())
        {
            // Drives are read through the installed administrator helper, which only reads (ADR-08); a FileCat that
            // runs as administrator already has the rights the helper would ask for, and reads them itself.
            string exchange = paths.ElevationExchangeDirectory;
            Recovery.OpenDevice = (device, name, ct) => FileCat.Platform.Windows.Recovery.SelectedDiskInterfaceSource.Bind(
                device, WindowsTokenAuthority.IsHighIntegrity
                    ? FileCat.Platform.Windows.Recovery.DirectDeviceSource.Open(device, name)
                    : FileCat.Platform.Windows.Recovery.BrokeredDeviceSource.Open(device, name, paths.IsPortable, exchange, ct));
            Recovery.SharesDisk = FileCat.Platform.Windows.Recovery.DeviceTopology.SharesDisk;
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            // Drives are read directly when this user may, otherwise through the system's own authorization, which hands
            // over a descriptor that only reads: UDisks2 and polkit on Linux, authopen on macOS (D-47). On Linux that
            // descriptor also holds the kernel's exclusive claim on the device (terminal gate 1): it is refused while a file
            // system on the device is mounted, and while it is open nothing can mount one, so no FileCat of any version
            // (1.0.0 takes no machine guard) and no other program writes files to the device during the scan.
            Recovery.OpenDevice = (device, name, ct) =>
            {
                Core.Diagnostics.TraceCheckpoints.Pass("before-open");
                var source = FileCat.Recovery.Unix.UnixDeviceSource.Open(device, name, ct);
                Core.Diagnostics.TraceCheckpoints.Pass("after-open");
                return source;
            };
            Recovery.SharesDisk = FileCat.Recovery.Unix.UnixDisks.SharesDisk;
        }
        Providers.Register(Recovery);
        // Drives coming and going: This PC lists them anew, and panels leave a drive that is gone (plan §8.2).
        Drives = new DriveWatcher(() => Providers.TryGet(Schemes.Computer, out var p) && p is ComputerProvider computer ? computer.CurrentRoots() : []);
        Zip.OtherArchives = Archives;
        Zip.SpoolForeignMember = Archives.Spool;
        if (Providers.Get(Schemes.FileSystem) is LocalFileSystemProvider local) local.ContainerDetector = new ContainerDetectors(Zip, Archives);
        // macOS asks the person once per kind of protected place; FileCat keeps which kinds it has seen answered (I685).
        if (OperatingSystem.IsMacOS()) SystemPrompts.KeepAnswersIn(Path.Combine(paths.LocalDirectory, "macos-privacy-answers.txt"));
        Formatters.DateFormat = Settings.DateFormat;
        Jobs = new Core.Jobs.JobManager(Platform.FileOperations, Providers, paths.JournalDirectory,
            archiveBackends ?? Core.Archives.ArchiveJobBackends.Empty, storageTransforms ?? ReleaseStorageTransforms(Platform, paths),
            qualifyNativeArm64Storage ? FileCat.Platform.Windows.WindowsStorageReviewEvidence.CreateArm64QualificationJournal :
                FileCat.Platform.Windows.WindowsStorageReviewEvidence.IsSupportedHost ? FileCat.Platform.Windows.WindowsStorageReviewEvidence.CreateReleaseJournal : null,
            qualifyNativeArm64Storage ? FileCat.Platform.Windows.WindowsStorageReviewEvidence.Arm64QualificationBackend :
                FileCat.Platform.Windows.WindowsStorageReviewEvidence.IsSupportedHost ? FileCat.Platform.Windows.WindowsStorageReviewEvidence.ReleaseBackend : null,
            createPermissionJournal: (leaf, ct) => OperatingSystem.IsWindows()
                ? FileCat.Platform.Windows.WindowsAnalysisPrivateDirectory.CreatePermissionJournal(paths.JournalDirectory, leaf, ct)
                : Core.Analysis.UnixAnalysisPrivateDirectory.CreatePermissionJournal(paths.JournalDirectory, leaf, ct),
            mutationCoordinator: mutationCoordinator);
        Archives.MutationAvailability = plan => Jobs.CanReviewArchive(plan) ? Jobs.ArchiveAvailability(plan)
            : Core.Archives.ArchiveJobAvailability.Unqualified;
        // A ZIP route composed here moves ZIP changes to the worker profile, available or refused with its reason; without
        // one, ZIP keeps its existing route.
        Zip.RouteComposed = Jobs.CoversArchive;
        Zip.MutationAvailability = Archives.MutationAvailability;
        // SFTP (P6): FileCat's own known_hosts beside its state, seeded read-only by OpenSSH's.
        // FTP and FTPS (P8) share the remote stack; FTPS certificates the OS does not accept are pinned only on request.
        Sftp = new Remote.Sftp.SftpConnections(FindRemoteProfile,
            new Remote.Sftp.ProtocolConnector(sftpConnector ?? new Remote.Sftp.SshNetConnector(), new Remote.Ftp.FluentFtpConnector()),
            new Remote.Sftp.HostKeyTrust(Path.Combine(paths.LocalDirectory, "known_hosts"), mutationCoordinator: mutationCoordinator),
            Platform.Secrets, new RefusingInteraction(),
            new Remote.Ftp.CertificateTrust(Path.Combine(paths.LocalDirectory, "trusted_certificates"), mutationCoordinator));
        Sftp.ProfileChanged += p =>
        {
            if (!p.Temporary) SaveSettings();
        };
        SftpProvider = new Remote.Sftp.SftpProvider(Sftp, () => Settings.RemoteProfiles, p =>
        {
            lock (_temporaryProfiles)
            {
                var same = _temporaryProfiles.FirstOrDefault(t => string.Equals(t.Host, p.Host, StringComparison.OrdinalIgnoreCase) && t.Port == p.Port && t.User == p.User);
                if (same is not null) return same;
                _temporaryProfiles.Add(p);
                return p;
            }
        });
        Providers.Register(SftpProvider);
        Remote.Sftp.SftpJobs.Register();
        // Shell handlers run only in the restricted helper beside FileCat (plan §8.2, TV-16), started on first use.
        if (FileCat.Platform.Windows.Shell.ShellHostClient.FindExecutable() is { } shellHelper)
        {
            ShellPictures = new FileCat.Platform.Windows.Shell.ShellPreviews(new FileCat.Platform.Windows.Shell.ShellHostClient(shellHelper), () => Settings.ShellPicturesOnNetworkAndRemovable);
            _trustVerifier = new FileCat.Platform.Windows.Shell.CabinetTrustVerifier(shellHelper);
        }
        Core.Inspect.Inspectors.TrustVerifier = _trustVerifier;
        EditSessions = editSessionFactory is null ? ProductionEditSessions(paths, Platform.FileOperations)
            : editSessionFactory(paths,Platform.FileOperations);
        var ownership = ownershipOverride ?? Platform.Ownership;
        PrincipalNames = new PrincipalNames(ownership);
        PermissionPrincipalNames = new PermissionPrincipalNames(ownership,
            OperatingSystem.IsMacOS() ? principal => DarwinPrincipalNames.LookUp(principal, ownership) : null);
        Metadata = new Core.Metadata.MetadataService(Io, metadataClock ?? (() => Environment.TickCount64),
            maxCache: metadataCacheSize, ownership: ownership, names: PrincipalNames, fileRecords: Platform.FileRecords);
        // Checksums and signatures beside files (D-57): results kept in the cache folder; trusted minisign keys in the keys
        // folder (made now, so the advice that names it points to a folder that is there).
        // Its user's alone on Linux and macOS, as FileCat's other folders: the process umask made it group-writable (0775,
        // RC rehearsal, 18 December 2026). A folder an earlier version made keeps its mode; its parent is 0700.
        try
        {
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(KeyDirectory);
            else Directory.CreateDirectory(KeyDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var verification = new Core.Verification.VerificationService(
            new Core.Verification.VerificationCache(Path.Combine(paths.CacheDirectory, "verification.jsonl")),
            () => (long)Math.Max(0, Settings.VerifyAutomaticallyUpToMiB) << 20,
            () => [KeyDirectory]);
        // A changed checksum file or signature makes the shown results stale: they are asked for again.
        verification.SidecarsChanged += _ => Metadata.Invalidate();
        Core.Verification.VerificationService.Current = verification;
        Columns = new Controls.ColumnProfileSet(Settings.ColumnProfiles);
        // Widths chosen by dragging and edited profiles persist immediately.
        Columns.Changed += () =>
        {
            Settings.ColumnProfiles = Columns.ToSettings();
            // Profiles transferred into an administrator session are shown there; they stay the user's own settings.
            if (!_applyingTransferredColumns) SaveSettings();
        };
        RegisterSavedFilters();
    }

    /// <summary>The start-up sweeps of the temporary folder; already complete when they were not run.</summary>
    internal Task StartupSweep { get; }

    /// <summary>
    /// Removes what earlier sessions left in the profile's temporary folder, a day on: staged drags, pasted virtual files
    /// and spooled archive members. Never in an elevated or root FileCat (I645, <see cref="IShellServices.IsElevated"/>):
    /// its temporary folder is the ordinary account's, which every program of that account can change, so a link planted
    /// there could make the sweeps change or delete what only an administrator may. An elevated FileCat leaves nothing
    /// there to sweep (it refuses drags out of archives and virtual pastes, and keeps archive members in memory), and since
    /// I655 neither does root, whose temporary folder is in its own session folder (<see cref="AppPaths.UsesRootSession"/>).
    /// </summary>
    internal static Task SweepTemporaryFolders(AppPaths paths, bool elevatedOrRoot,
        AccountMutationCoordinator? mutationCoordinator = null)
    {
        if (elevatedOrRoot) return Task.CompletedTask;
        return Task.Run(() =>
        {
            using var owner = mutationCoordinator?.TryAcquire();
            if (mutationCoordinator is not null && owner is null)
            {
                AppLog.Info("Startup temporary cleanup deferred because another FileCat session owns account file changes.");
                return;
            }
            owner?.Verify();
            Core.Operations.DragStaging.Sweep(paths.TempDirectory, TimeSpan.FromDays(1));
            owner?.Verify();
            ClipboardVirtualStaging.Sweep(paths.TempDirectory, TimeSpan.FromDays(1));
            owner?.Verify();
            paths.SweepTemporaryLeftovers(TimeSpan.FromDays(1));
            owner?.Verify();
        });
    }

    /// <summary>Mask prompt suggestions: saved filters first (as <c>@name</c>), then recent masks.</summary>
    public IReadOnlyList<string> MaskSuggestions() =>
        Settings.SavedFilters.Select(f => "@" + f.Name).Concat(History.Masks).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Column profiles shared by all tabs (Alt+0–9).</summary>
    public Controls.ColumnProfileSet Columns { get; }

    public Core.Metadata.MetadataService Metadata { get; }
    public PrincipalNames PrincipalNames { get; }
    internal IReadOnlyList<Core.Jobs.InterruptedJob> ScanPermissionHistory(CancellationToken cancellation = default)
    {
        if (Core.Permissions.ReviewedPermissionOperation.ProcessRefusal() is not null) return [];
        string parent = Paths.JournalDirectory;
        string name = Core.Jobs.PermissionJournalNames.Directory;
        string path = Path.Combine(parent, name);
        if (!Directory.Exists(path)) return [];
        using Core.Analysis.AnalysisPrivateDirectory directory = OperatingSystem.IsWindows()
            ? new FileCat.Platform.Windows.WindowsAnalysisPrivateDirectory(parent, name)
            : Core.Analysis.UnixAnalysisPrivateDirectory.OpenPermissionJournalDirectory(parent);
        return Core.Jobs.PermissionJournalRecovery.Scan(directory, path, cancellation);
    }
    public PermissionPrincipalNames PermissionPrincipalNames { get; }

    public FileCat.Recovery.RecoveryProvider Recovery { get; }

    /// <summary>Tells when drives or mount points come and go (checked while the main window listens).</summary>
    public DriveWatcher Drives { get; }

    public Core.Archives.ZipProvider Zip { get; private set; } = null!;

    /// <summary>Read-only archive formats other than ZIP.</summary>
    public FileCat.Archives.ArchiveProvider Archives { get; } = null!;

    public Core.Jobs.JobManager Jobs { get; }

    // Native authority is retained by the adapter through the complete approval/action lifetime.
    internal Func<string, Guid, CancellationToken, Core.Archives.IArchiveContentCleanupRecoveryLease>? ArchiveCleanupLease { get; set; }
        = OperatingSystem.IsWindows() ? FileCat.Platform.Windows.Archives.WindowsArchiveCleanupRecovery.OpenCurrentLease : null;
    internal Func<string, Guid, CancellationToken, Core.Archives.IArchiveCreationCleanupLease>? ArchiveCreationCleanupLease { get; set; }
        = OperatingSystem.IsWindows() ? FileCat.Platform.Windows.Archives.WindowsArchiveCreationCleanupRecovery.OpenCurrentLease
        : OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? Core.Archives.Unix.UnixArchiveCreationCleanupRecovery.OpenCurrentLease : null;
    // A change that never reached publication: a fresh exclusive journal and folder scope; objects bound by recorded identity.
    internal Func<string, Guid, CancellationToken, Core.Archives.IArchiveDiscardLease>? ArchiveDiscardLease { get; set; }
        = OperatingSystem.IsWindows() ? FileCat.Platform.Windows.Archives.WindowsArchiveDiscard.OpenRecovery
        : OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? Core.Archives.Unix.UnixArchiveDiscard.OpenRecovery : null;
    // Unix exchange updates: a fresh exclusive journal/folder scope; inspection and cleanup re-observe every object.
    internal Func<string, Guid, CancellationToken, Core.Archives.Unix.UnixArchiveExchangeRecovery>? ArchiveExchangeRecovery { get; set; }
        = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? (path, nonce, ct) => Core.Archives.Unix.UnixArchiveExchangeRecovery.Open(path, nonce, ct) : null;

    /// <summary>SFTP connections (leases, host keys, secrets); the main window supplies the prompts.</summary>
    public Remote.Sftp.SftpConnections Sftp { get; }
    public Remote.Sftp.SftpProvider SftpProvider { get; }
    private readonly List<RemoteProfile> _temporaryProfiles = [];

    /// <summary>A saved connection, or one typed as an sftp:// address this session.</summary>
    public RemoteProfile? FindRemoteProfile(string id)
    {
        var saved = Settings.RemoteProfiles.FirstOrDefault(p => p.Id == id);
        if (saved is not null) return saved;
        lock (_temporaryProfiles) return _temporaryProfiles.FirstOrDefault(p => p.Id == id);
    }

    /// <summary>Until a window can ask, connections that need the user are refused rather than left waiting.</summary>
    private sealed class RefusingInteraction : Remote.Sftp.IRemoteInteraction
    {
        public Remote.Sftp.HostKeyDecision DecideHostKey(RemoteProfile profile, Remote.Sftp.HostKeyCheck check) => Remote.Sftp.HostKeyDecision.Reject;
        public Remote.Sftp.SecretAnswer? AskSecret(RemoteProfile profile, Remote.Sftp.SecretRequest request) => null;
        public IReadOnlyList<string>? AnswerPrompts(RemoteProfile profile, string instruction, IReadOnlyList<(string Prompt, bool Echo)> prompts) => null;
    }
    /// <summary>Persistent external edits of archive members (plan §14.2).</summary>
    public Core.Edit.EditSessionStore EditSessions { get; }
    public Core.Search.ResultSetProvider ResultSets { get; }
    internal AnalysisPanelFolderProvider AnalysisPanelFolders { get; } = new();
    internal Func<AnalysisPanelFolder, bool>? ShowAnalysisPanelFolder { get; set; }
    internal Func<ItemRef, bool>? ShowAnalysisPanelTarget { get; set; }
    /// <summary>M-05: opens the folder that holds the target in the workspace, with the target selected.</summary>
    internal Func<ItemRef, bool>? SelectAnalysisPanelTarget { get; set; }
    /// <summary>I-02: the active panel's filesystem folder, which a new analysis offers to scan; null when it shows none.</summary>
    internal Func<string?>? ActivePanelFolder { get; set; }
    /// <summary>Shell thumbnails and per-file icons from the restricted helper; null where this build has none.</summary>
    public FileCat.Platform.Windows.Shell.ShellPreviews? ShellPictures { get; }
    private readonly Core.Inspect.ISignatureTrustVerifier? _trustVerifier;

    /// <summary>The helper, when the user allows Shell pictures.</summary>
    public FileCat.Platform.Windows.Shell.ShellPreviews? AllowedShellPictures => Settings.ShellPictures ? ShellPictures : null;

    /// <summary>Named, persistent reference sets (P7).</summary>
    public Core.Search.WorkingSets WorkingSets { get; }

    public static AppServices Current { get; private set; } = null!;

    public AppPaths Paths { get; }
    public AppSettings Settings { get; }
    /// <summary>The sizes the user gave resizable dialogs, kept with <see cref="Settings"/>.</summary>
    internal DialogSizeStore DialogSizes { get; }

    /// <summary>Public keys FileCat trusts for signatures beside files (minisign's .pub files), in the profile.</summary>
    public string KeyDirectory => Paths.KeysDirectory;
    public StateLoadStatus SettingsStatus { get; }
    /// <summary>A rejected appearance profile is displayed from the last valid backup and its primary stays read-only.</summary>
    public string? AppearanceWarning { get; }
    public HistoryState History { get; }
    public StateLoadStatus HistoryStatus { get; }
    public IndexMemoryBudget ListingIndexes { get; internal set; } = IndexMemoryBudget.Shared;
    internal int MetadataSnapshotMaxRows { get; set; } = 1_000_000;
    internal int MetadataSnapshotMaxCharacters { get; set; } = 16_000_000;
    public DeviceIoScheduler Io { get; }
    internal AnalysisProtectedObjects AnalysisProtection { get; }
    public IUiDispatcher Ui { get; }
    internal AnalysisSavedReferences AnalysisSavedReferences { get; }
    private DiskSpaceWindowManager? _diskSpace;
    internal DiskSpaceWindowManager DiskSpace => _diskSpace ??= new(this);
    internal bool HasTemporaryAnalyses => _diskSpace?.HasTemporaryWork == true;
    internal AnalysisRollingHistoryController AnalysisHistory { get; }
    public CommandRegistry Commands { get; }
    public Keymap Keymap { get; private set; }
    public IconProvider Icons { get; }
    public IPlatform Platform { get; }
    public IPermissionService Permissions { get; }
    internal LinuxPermissionBroker? LinuxBroker { get; }
    public IShellServices Shell { get; internal set; }
    internal IReadOnlyList<CloudSyncRoot> CloudSyncRoots { get; }
    public ProviderRegistry Providers { get; }

    public bool SettingsReadOnly => SettingsStatus is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or StateLoadStatus.UnavailableReadOnly;
    internal bool HistoryReadOnly => HistoryStatus is StateLoadStatus.NewerSchemaReadOnly or StateLoadStatus.OversizedReadOnly or StateLoadStatus.UnavailableReadOnly;

    /// <summary>Constructs an isolated composition root at explicit paths (including headless UI tests).</summary>
    /// <param name="sftpConnector">Tests connect to an in-memory server instead of SSH.NET.</param>
    public static AppServices CreateForPaths(AppPaths paths, Remote.Sftp.ISftpConnector? sftpConnector = null) => new(paths, sftpConnector);

    /// <summary>Qualifies shared job admission across separate desktop profiles before installed-root startup wiring.</summary>
    internal static AppServices CreateForPathsWithMutationOwner(AppPaths paths, AccountMutationCoordinator owner) =>
        new(paths, mutationCoordinator: owner);

    internal static AppServices CreateForPathsWithPermissions(AppPaths paths, IPermissionService permissionService) =>
        new(paths, permissionService: permissionService);

    internal static AppServices CreateForPathsWithLinuxPermissionBroker(AppPaths paths, string busSocket) =>
        new(paths, linuxPermissionBroker: new(busSocket));

    /// <summary>
    /// Tests (I645): a composition that takes this process to be elevated or root, or not, for its start-up sweeps of the
    /// temporary folder only; everything else asks the token itself.
    /// </summary>
    internal static AppServices CreateForPathsWithStartupAuthority(AppPaths paths, bool elevatedOrRoot) =>
        new(paths, elevatedOrRoot: elevatedOrRoot);

    internal static AppServices CreateForPathsWithAdministratorRegistry(AppPaths paths,
        FileCat.Platform.Windows.AdministratorTransferRegistry registry) => new(paths, administratorRegistry: registry);

    internal static AppServices CreateForPathsWithStorageTransforms(AppPaths paths, IStorageTransforms storageTransforms,
        bool qualifyNativeArm64Storage = false) =>
        new(paths, storageTransforms: storageTransforms, qualifyNativeArm64Storage: qualifyNativeArm64Storage);

    internal static AppServices CreateForPathsWithOwnership(AppPaths paths, IOwnership ownership, int cacheSize = 50_000,
        Func<long>? clock = null) => new(paths, ownershipOverride: ownership, metadataCacheSize: cacheSize, metadataClock: clock);

    // Explicit native-store test composition. Ordinary startup keeps the legacy store until qualification.
    internal static AppServices CreateForPathsWithEditSessions(AppPaths paths,
        Func<AppPaths,IFileSystemOperations,Core.Edit.EditSessionStore> factory,
        Remote.Sftp.ISftpConnector? sftpConnector = null,Core.Archives.ArchiveJobBackends? archiveBackends = null)
    {ArgumentNullException.ThrowIfNull(factory);return new(paths,sftpConnector,archiveBackends,factory);}

    // Explicit isolated composition for qualifying the real workflows; ordinary startup never adds these backends.
    internal static AppServices CreateForPathsWithArchiveBackends(AppPaths paths, Core.Archives.ArchiveJobBackends archiveBackends,
        Remote.Sftp.ISftpConnector? sftpConnector = null) => new(paths, sftpConnector, archiveBackends);

    /// <param name="overrideRoot">Isolated state root (the TV-01 benchmark never touches the user's profile).</param>
    /// <param name="dataRoot">--data: everything FileCat writes goes below this folder.</param>
    public static AppServices Initialize(string? profile, string? overrideRoot = null, string? dataRoot = null,
        string? analysisScratchParent = null, AccountMutationCoordinator? mutationCoordinator = null)
    {
        Current = new AppServices(AppPaths.Resolve(profile, overrideRoot: overrideRoot, dataRoot: dataRoot,
            analysisScratchParent: analysisScratchParent), archiveBackends: ProductionArchiveBackends(),
            mutationCoordinator: mutationCoordinator);
        return Current;
    }

    /// <summary>
    /// Every native writing format for the qualification host, through each platform's production boundary: AppContainer
    /// workers on Windows, confined workers on Linux and sandboxed workers on macOS, all from the published application.
    /// </summary>
    internal static Core.Archives.ArchiveJobBackends QualificationBackends(string workerExecutable)
    {
        ArgumentException.ThrowIfNullOrEmpty(workerExecutable);
        Core.Archives.ArchiveWriteFormat[] formats = [Core.Archives.ArchiveWriteFormat.Tar, Core.Archives.ArchiveWriteFormat.TarGzip,
            Core.Archives.ArchiveWriteFormat.TarBzip2, Core.Archives.ArchiveWriteFormat.TarZstd, Core.Archives.ArchiveWriteFormat.Rar5,
            Core.Archives.ArchiveWriteFormat.SevenZip, Core.Archives.ArchiveWriteFormat.Gzip, Core.Archives.ArchiveWriteFormat.Bzip2,
            Core.Archives.ArchiveWriteFormat.Zstd, Core.Archives.ArchiveWriteFormat.Cab];
        return new(formats.Select(format => PlatformArchiveBackend(format, workerExecutable)));
    }

    /// <summary>The platform's confined worker backend for one format, with workers from <paramref name="executable"/>.</summary>
    internal static Core.Archives.IArchiveJobBackend PlatformArchiveBackend(Core.Archives.ArchiveWriteFormat format, string executable) =>
        OperatingSystem.IsWindows() ? FileCat.Platform.Windows.Archives.WindowsArchiveJobBackend.Create(format, executable)
        : OperatingSystem.IsLinux() ? Core.Archives.Linux.LinuxArchiveJobBackend.Create(format, executable)
        : OperatingSystem.IsMacOS() ? Core.Archives.MacOS.MacArchiveJobBackend.Create(format, executable)
        : throw new PlatformNotSupportedException("No archive worker launcher exists for this platform.");

    /// <summary>
    /// The released storage composition. On Windows the platform's compression adapter gains EFS protection and key backup
    /// where the EFS edition gate passes; the key backup wizard and parented key comparisons run on the UI thread.
    /// </summary>
    private static IStorageTransforms ReleaseStorageTransforms(IPlatform platform, AppPaths paths) =>
        OperatingSystem.IsWindows() && platform is FileCat.Platform.Windows.WindowsPlatform
            ? FileCat.Platform.Windows.WindowsStorageTransforms.CreateReleaseWithEfs(() => paths.LocalDirectory,
                static show => AskOnUi(show), static compare => AskOnUi(compare))
            : platform.StorageTransforms;

    // The key backup wizard and a key provider's questions (a smart card's PIN) wait for a person on the UI thread. A device
    // call that asks them waits for that person, not for its drive (I684).
    private static T AskOnUi<T>(Func<T> ask)
    {
        using (DeviceIoScheduler.AwaitingUser()) return Avalonia.Threading.Dispatcher.UIThread.Invoke(ask);
    }

    private static void AskOnUi(Action ask)
    {
        using (DeviceIoScheduler.AwaitingUser()) Avalonia.Threading.Dispatcher.UIThread.Invoke(ask);
    }

    internal static bool CanQualifyNtfsStorage(bool nativeArm64) => (nativeArm64
        ? FileCat.Platform.Windows.WindowsStorageTransforms.IsNativeArm64QualificationHost
        : FileCat.Platform.Windows.WindowsStorageTransforms.IsQualifiedHost) && !WindowsTokenAuthority.IsHighIntegrity;

    /// <summary>Creates the native qualification host with isolated state and explicitly selected backends.</summary>
    internal static AppServices InitializeForQualification(AppPaths paths, Core.Archives.ArchiveJobBackends archiveBackends,
        bool qualifyNtfsStorage = false, bool nativeArm64Storage = false, Action<bool>? compressionSetReturned = null)
    {
        ArgumentNullException.ThrowIfNull(paths); ArgumentNullException.ThrowIfNull(archiveBackends);
        if ((nativeArm64Storage && !qualifyNtfsStorage) || (qualifyNtfsStorage && !CanQualifyNtfsStorage(nativeArm64Storage)))
            throw new PlatformNotSupportedException("NTFS storage review qualification requires a non-elevated Windows 11 process on the selected native architecture.");
        var storage = qualifyNtfsStorage ? new FileCat.Platform.Windows.WindowsStorageTransforms(
            efsSetupBaseDirectory: () => paths.LocalDirectory, qualifyNativeArm64: nativeArm64Storage,
            compressionSetReturnedForQualification: compressionSetReturned)
            .CreateEfsJobCandidate(static show => AskOnUi(show), invokeProviderOwner: static compare => AskOnUi(compare)) : null;
        Current = new AppServices(paths, archiveBackends: archiveBackends, storageTransforms: storage, qualifyNativeArm64Storage: nativeArm64Storage);
        return Current;
    }

    /// <summary>
    /// Plan §16.1: only qualified format/runtime/filesystem routes are registered (see <see cref="Core.Archives.ArchiveWriteRoutes"/>);
    /// with none qualified this is null and native archive writing stays unavailable, with its reason, while reading continues.
    /// </summary>
    internal static Core.Archives.ArchiveJobBackends? ProductionArchiveBackends() =>
        // A sandboxed worker has not been shown to retain the host machine and account locks until retirement
        // after the UI dies. Do not register any writing format in this development-only Flatpak route.
        DesktopReleaseFeatures.FlatpakBridgeRoute ? null :
            Core.Archives.ArchiveWriteRoutes.Compose(Core.Archives.ArchiveWriteRoutes.Qualified, RouteRuntime(),
                format => PlatformArchiveBackend(format, Environment.ProcessPath!), FileSystemOf, PlatformTargetProblem);

    /// <summary>
    /// The runtime the routes are listed for: this process's own, unless it runs emulated (an x64 build on an Arm64
    /// machine), where no route was qualified, so nothing is composed.
    /// </summary>
    internal static string RouteRuntime() => Core.Archives.ArchiveHostRouteFacts.RuntimeIdentifier();

    /// <summary>Why this platform's writer cannot write an archive path at all, or null (see the backends' TargetProblem).</summary>
    internal static string? PlatformTargetProblem(string archivePath) =>
        OperatingSystem.IsWindows() ? FileCat.Platform.Windows.Archives.WindowsArchiveJobBackend.TargetProblem(archivePath)
        : OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() ? Core.Archives.Unix.UnixArchiveJobBackend.TargetProblem(archivePath)
        : null;

    /// <summary>
    /// Ledger rows 4 and 8: the edit store through its qualification gate (<see cref="Core.Edit.NativeEditStorage"/>). Native
    /// private storage, in its own root beside the legacy folder, only for a qualified runtime and filesystem; with none
    /// qualified this is the legacy store and the native-only edit actions keep saying why they are unavailable.
    /// </summary>
    internal static Core.Edit.EditSessionStore ProductionEditSessions(AppPaths paths, IFileSystemOperations fileOperations) =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
            ? Core.Edit.EditSessionStore.OpenProductionUnix(paths.EditSessionsDirectory, paths.NativeEditSessionsDirectory, fileOperations)
            : ComposeEditSessions(Core.Edit.NativeEditStorage.Qualified, paths, fileOperations);

    internal static Core.Edit.EditSessionStore ComposeEditSessions(IReadOnlyList<Core.Edit.NativeEditStorage.Route> routes, AppPaths paths,
        IFileSystemOperations fileOperations)
    {
        Func<string, bool, CancellationToken, Core.Edit.EditDirectoryLease>? open = null;
        Func<string, CancellationToken, Core.Edit.EditSaveCopyDestination>? copyOpen = null;
        if (OperatingSystem.IsWindows())
        {
            open = (path, requirePrivate, ct) => FileCat.Platform.Windows.Archives.WindowsEditDirectoryLease.OpenRoot(path, requirePrivate, ct);
            copyOpen = FileCat.Platform.Windows.Archives.WindowsEditSaveCopyDestination.Open;
        }
        else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            open = (path, requirePrivate, ct) => Core.Edit.UnixEditDirectoryLease.OpenRoot(path, requirePrivate, ct);
            copyOpen = Core.Archives.Unix.UnixEditSaveCopyDestination.Open;
        }
        return Core.Edit.NativeEditStorage.Compose(routes, RouteRuntime(),
            paths.EditSessionsDirectory, paths.NativeEditSessionsDirectory, fileOperations, FileSystemOf, open, copyOpen);
    }

    /// <summary>The filesystem of the mount that holds <paramref name="folder"/>, or null when it cannot be established.</summary>
    internal static string? FileSystemOf(string folder) => Core.Archives.ArchiveHostRouteFacts.FileSystemOf(folder);

    /// <summary>
    /// A mapped network drive reports its server's file system ("NTFS" for a Windows share), but no route or store is
    /// qualified on a share: it has none here. A ZIP there keeps the old route, as a UNC path does.
    /// </summary>
    internal static string? LocalFileSystem(DriveType type, string format) => Core.Archives.ArchiveHostRouteFacts.LocalFileSystem(type, format);

    public void ReloadKeymap() => Keymap = new Keymap(Commands, Settings.KeyBindings);

    /// <summary>
    /// The servers already reached (D-54): those of mapped network drives, then of the folder history and bookmarks,
    /// most recent first.
    /// </summary>
    internal IEnumerable<string> KnownNetworkServers()
    {
        var servers = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType == DriveType.Network && FileCat.Platform.Windows.WindowsNetwork.GetRemoteName(drive.Name.TrimEnd('\\')) is { } remote &&
                        PathUtil.GetUncServer(remote) is { } server) servers.Add(server.TrimStart('\\'));
                }
                catch (IOException) { }
            }
        }
        // Read off the UI thread while navigating adds to the history: copies, not enumerations of the live lists.
        foreach (var location in History.Folders.ToArray().Select(h => h.Location).Concat(History.Bookmarks.ToArray().Select(b => b.Location)))
        {
            if (location?.Root is not { } root) continue;
            string path = root.Path;
            if (root.Scheme == Schemes.Network && path.Length > 0)
            {
                // \\server on Windows, smb://server/share elsewhere.
                if (Core.Network.UnixNetworkProvider.Parse(path).Server is { } smb) servers.Add(smb);
                else servers.Add(path.TrimStart('\\'));
            }
            else if (root.IsFileSystem && PathUtil.GetUncServer(path) is { } server) servers.Add(server.TrimStart('\\'));
            // A share gvfs mounted: …/gvfs/smb-share:server=NAME,share=SHARE/…
            else if (root.IsFileSystem && path.Split('/').Select(Core.Network.SmbTools.ParseGvfsName).FirstOrDefault(g => g is not null) is { } gvfs)
                servers.Add(gvfs.Server);
        }
        return servers.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Settings or history were saved (or would have been): bookmarks, saved servers, and other places may have changed.</summary>
    public event Action? Saved;

    /// <summary>
    /// A state file could not be saved: what the user should be told, once per file per session (the layout is saved
    /// every minute, and a full disk or a folder made read-only would otherwise say so every minute). Raised on the
    /// thread that tried; FileCat retries on later changes, with Linux volume refusals rate limited.
    /// </summary>
    public event Action<string>? StateSaveFailed;

    private readonly HashSet<string> _saveFailuresReported = [];
    private readonly Dictionary<string, (Type Type, string Message)> _saveFailuresLogged = [];

    /// <summary>Logs a failed save without flooding the log for one persistent cause; tells the user once per session.</summary>
    public void ReportSaveFailure(string what, Exception ex)
    {
        bool notify;
        lock (_saveFailuresReported)
        {
            // These writers report a verified success below, so a later recurrence can be logged again.
            bool coalesce = what is "settings" or "history" or "window layout";
            bool log = !coalesce || !_saveFailuresLogged.TryGetValue(what, out var previous) ||
                previous.Type != ex.GetType() || previous.Message != ex.Message;
            if (log)
            {
                if (coalesce) _saveFailuresLogged[what] = (ex.GetType(), ex.Message);
                AppLog.Error($"Saving {what} failed", ex);
            }
            notify = _saveFailuresReported.Add(what);
        }
        if (!notify) return;
        StateSaveFailed?.Invoke(ProcessAuthority.IsElevatedOrRoot
            ? ElevatedSaveNotice(what, OperatingSystem.IsWindows())
            : $"FileCat could not save its {what}: {ex.Message} It keeps trying; until it can, changes to them will not survive a restart." +
              LocalStateVolumeRepairAdvice(Paths, ex));
    }

    internal static string LocalStateVolumeRepairAdvice(AppPaths paths, Exception ex) =>
        OperatingSystem.IsLinux() && ex.Message.Contains("needs a verified local state volume", StringComparison.Ordinal)
            ? " State directory: " + Formatters.SafeName(paths.SettingsDirectory) +
              ". Choose a private, verified local location with --data <directory> or XDG_CONFIG_HOME and XDG_DATA_HOME before launch. " +
              "State moved to an unencrypted location will be stored unencrypted."
            : string.Empty;

    /// <summary>Let a later failure be logged again after this state has saved successfully.</summary>
    internal void ReportSaveSucceeded(string what)
    {
        lock (_saveFailuresReported) _saveFailuresLogged.Remove(what);
    }

    /// <summary>
    /// What an administrator window (Windows), or FileCat running as root, says the first time it does not save state: it
    /// keeps out of the profile on purpose (I655), so it does not keep trying.
    /// </summary>
    internal static string ElevatedSaveNotice(string what, bool windows) =>
        $"FileCat did not save its {what} while running {ProcessAuthority.RunningAsOn(windows)}. " +
        $"{ProcessAuthority.UsualProcessAdviceOn(windows, "it")} to save changes.";

    private readonly WindowsSettingsFile? _windowsSettings;
    private readonly SharedStateFile<AppSettings>? _sharedSettings;
    private readonly SharedStateFile<HistoryState> _sharedHistory;
    private readonly AccountMutationCoordinator? _mutationCoordinator;
    private readonly StateVolumeSaveRetryGate _settingsSaveRetry = new();
    private readonly StateVolumeSaveRetryGate _historySaveRetry = new();

    /// <summary>One hold on the machine-wide exclusive scan, or null with the reason it cannot be had now.</summary>
    internal delegate IDisposable? DeviceScanAdmission(out string? refusal);

    /// <summary>
    /// Enters the exclusive machine scan a live device is read under (the desktop's launch admission on Windows, Linux and
    /// macOS); null where this FileCat took no machine guard (tests). A Linux live-device scan refuses without it (terminal
    /// gate 1); elsewhere FileCat then relies on its census and write checks.
    /// </summary>
    internal DeviceScanAdmission? EnterDeviceScan { get; set; }
    private bool _applyingTransferredColumns;

    private void SaveWithMutationOwner(Action save)
    {
        using var owner = _mutationCoordinator?.TryAcquire();
        if (_mutationCoordinator is not null && owner is null)
            throw new IOException("Another FileCat session owns account file changes; the state save was deferred.");
        owner?.Verify();
        save();
        owner?.Verify();
    }

    /// <summary>
    /// Shows column profiles copied from the user's session, validated as saved settings are, without saving them: an
    /// administrator session cannot write the user's settings. Only columns that read file-system metadata are shown
    /// (<see cref="Controls.ColumnProfileSet.ElevatedKeys"/>); the titles of the others are returned. Applied is false, with
    /// nothing changed, when no profile is usable.
    /// </summary>
    internal (bool Applied, string[] Withheld) ApplyTransferredColumns(IReadOnlyList<ColumnProfile> profiles)
    {
        var (shown, withheld) = Controls.ColumnProfileSet.ForElevatedSession(profiles);
        _applyingTransferredColumns = true;
        try { return (Columns.ReplaceFromSettings(shown), withheld); }
        finally { _applyingTransferredColumns = false; }
    }

    internal AdministratorTransferPreferences? AdministratorTransfers { get; }
    internal string? AdministratorTransferWarning { get; }
    internal WorkspaceTransfer? RememberedAdministratorWorkspace { get; }
    internal string? AdministratorWorkspaceWarning { get; }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal WindowsSettingsFile NormalAppearanceSettings => _windowsSettings
        ?? throw new IOException("Open FileCat normally to access saved appearance settings.");

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal string TryReplaceNormalAppearance(WindowsSettingsFile.Review review)
    {
        if (SettingsReadOnly) throw new IOException("The normal settings are read-only.");
        return NormalAppearanceSettings.ReplaceAppearance(review, Settings);
    }

    public void SaveSettings()
    {
        if (!SettingsReadOnly && _settingsSaveRetry.ShouldAttempt(LinuxVolumeTypeMayPermitRetry))
        {
            try { WriteSettings(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _settingsSaveRetry.Failed(ex);
                ReportSaveFailure("settings", ex);
            }
        }
        AnnounceStateSaved();
    }

    private bool LinuxVolumeTypeMayPermitRetry() =>
        !OperatingSystem.IsLinux() || WorkspaceAutosaveSlot.LinuxStateVolumeTypeMayPermitRetry(Paths.SettingsDirectory);

    internal void WriteSettings()
    {
        if (SettingsReadOnly) throw new IOException("FileCat settings are read-only.");
        SaveWithMutationOwner(() =>
        {
            if (OperatingSystem.IsWindows() && _windowsSettings is not null) _windowsSettings.Save(Settings);
            else _sharedSettings!.Save(Settings);
        });
        _settingsSaveRetry.Succeeded();
        ReportSaveSucceeded("settings");
    }

    /// <summary>Saved filters for <c>@name</c> in masks; looked up at parse time, so edits apply to the next mask.</summary>
    private void RegisterSavedFilters() =>
        Core.Selection.Mask.SavedFilters = name => Settings.SavedFilters.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))?.Mask;

    public void SaveHistory()
    {
        if (!HistoryReadOnly && _historySaveRetry.ShouldAttempt(LinuxVolumeTypeMayPermitRetry))
        {
            try { WriteHistory(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _historySaveRetry.Failed(ex);
                ReportSaveFailure("history", ex);
            }
        }
        AnnounceStateSaved();
    }

    internal void WriteHistory()
    {
        if (HistoryReadOnly) throw new IOException("The FileCat bookmark store is read-only.");
        SaveWithMutationOwner(() => _sharedHistory.Save(History));
        _historySaveRetry.Succeeded();
        ReportSaveSucceeded("history");
    }

    internal void WriteImportedWorkspace(string path, WorkspaceState state) =>
        SaveWithMutationOwner(() => JsonFileStore.SaveNew(path, state, StateJsonContext.Default.WorkspaceState));

    internal void AnnounceStateSaved() => Saved?.Invoke();

    /// <summary>Forgets recent locations and typed text (privacy). Bookmarks stay; pinned entries stay unless included.</summary>
    public void ClearHistory(bool includePinned)
    {
        History.Folders.RemoveAll(h => includePinned || !h.Pinned);
        History.Files.RemoveAll(h => includePinned || !h.Pinned);
        History.CommandLine.Clear();
        History.ApplyCommands.Clear();
        History.CopyDestinations.Clear();
        History.Masks.Clear();
        History.SearchNames.Clear();
        History.SearchTexts.Clear();
        History.SearchFolders.Clear();
        History.RecentCommands.Clear();
        SaveHistory();
    }

    public void RecordFolder(Location location)
    {
        if (location.Scheme == Schemes.AnalysisFolder) return;
        if (location.Scheme is Schemes.ResultSet && !Core.Search.ResultSetProvider.IsPersistent(location)) return;
        // A drive's deleted items open only from the drive, after its checks (release plan V09): not from the history.
        if (location.Scheme is Schemes.Recovery && FileCat.Recovery.RecoveryProvider.IsDevice(location)) return;
        var list = History.Folders;
        list.RemoveAll(h => h.Location == location && !h.Pinned);
        var existing = list.FirstOrDefault(h => h.Location == location);
        if (existing is not null) existing.LastUsedUtc = DateTime.UtcNow;
        else list.Insert(0, new HistoryEntry { Location = location, LastUsedUtc = DateTime.UtcNow });
        Trim(list);
    }

    public void RecordFile(Location parent, string name)
    {
        if (parent.Scheme == Schemes.AnalysisFolder) return;
        var list = History.Files;
        list.RemoveAll(h => h.Location == parent && h.Name == name && !h.Pinned);
        if (!list.Any(h => h.Location == parent && h.Name == name))
            list.Insert(0, new HistoryEntry { Location = parent, Name = name, LastUsedUtc = DateTime.UtcNow });
        Trim(list);
    }

    private void Trim(List<HistoryEntry> list)
    {
        int max = Math.Max(20, Settings.HistorySize);
        while (list.Count > max)
        {
            int idx = list.FindLastIndex(h => !h.Pinned);
            if (idx < 0) break;
            list.RemoveAt(idx);
        }
    }

    public static void RememberText(List<string> list, string value, int max = 50)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        list.RemoveAll(v => v == value);
        list.Insert(0, value);
        if (list.Count > max) list.RemoveRange(max, list.Count - max);
    }

    public void Dispose()
    {
        _diskSpace?.Dispose();
        _diskSpace = null;
        // Cancellation requests stop; the controller retains its owner until actual I/O
        // and release complete, including the existing shutdown-only close worker.
        _ = AnalysisHistory.StopMaintenanceAsync();
        Drives.Dispose();
        Recovery.CloseAll(); // drives' helper sessions end with FileCat
        WorkingSets.Dispose();
        ShellPictures?.Dispose();
        if (ReferenceEquals(Core.Inspect.Inspectors.TrustVerifier, _trustVerifier))
            Core.Inspect.Inspectors.TrustVerifier = null;
        Sftp.Dispose();
        Metadata.Dispose();
        PrincipalNames.Dispose();
        PermissionPrincipalNames.Dispose();
        Io.Dispose();
        Platform.Dispose();
    }
}
