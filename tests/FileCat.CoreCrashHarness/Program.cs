using System.Buffers.Binary;
using System.Text.Json;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Resources;
using FileCat.Core.Search;
using FileCat.Core.State;
using FileCat.Core.Analysis;
using FileCat.Core.Archives;

// H-19: what a program started through a command line receives, as its own parser and Windows' split it.
if (args is [ArgvProbe.Marker, ..])
    return ArgvProbe.Run(args);

if (args is ["--desktop-portal", .. var portalRequest] && OperatingSystem.IsLinux())
    return DesktopPortalHarness.Run(portalRequest);

if (args is ["--permissions-journal-crash", var journalParent, var journalBoundary])
    return await PermissionJournalCrash.Run(journalParent, journalBoundary);
if (args is ["--permissions-journal-crash", var routedParent, var routedBoundary, var journalRoute])
    return await PermissionJournalCrash.Run(routedParent, routedBoundary, journalRoute);

if (args is ["--copy-replace-crash", var replaceRoot, var replaceBoundary])
    return LinuxCopyReplacementCrash.Run(replaceRoot, replaceBoundary);

if (args is ["--copy-relative-folder-crash", var relativeFolderRoot])
    return LinuxRelativeFolderCrash.Run(relativeFolderRoot);

if (args is ["--continuation-crash", var continuationRoot, var continuationBoundary, var continuationRoute])
    return ContinuationCrash.Run(continuationRoot, continuationBoundary, continuationRoute);

if (args is ["--machine-guard-hold", var guardRoot])
    return MachineLaunchGuardHarness.Hold(guardRoot);
if (args is ["--machine-guard-probe", var probeRoot, var markerPath])
    return MachineLaunchGuardHarness.Probe(probeRoot, markerPath);
if (args is ["--account-owner-hold", var ownerGuardRoot, var ownerRoot])
    return MachineLaunchGuardHarness.HoldAccountOwner(ownerGuardRoot, ownerRoot);
if (args is ["--windows-guard-hold", var windowsScope, var windowsMarker])
    return MachineLaunchGuardHarness.HoldWindows(windowsScope, windowsMarker);
if (args is ["--windows-guard-probe", var probeScope, var probeMarker, var probeFile])
    return MachineLaunchGuardHarness.ProbeWindows(probeScope, probeMarker, probeFile);
if (args is ["--windows-account-owner-hold", var ownerScope, var ownerMarker, var windowsOwnerRoot])
    return MachineLaunchGuardHarness.HoldWindowsAccountOwner(ownerScope, ownerMarker, windowsOwnerRoot);
if (args is ["--mac-guard-hold", var macRoot, var macMarker])
    return MachineLaunchGuardHarness.HoldMac(macRoot, macMarker, owner: false);
if (args is ["--mac-account-owner-hold", var macOwnerRoot, var macOwnerMarker])
    return MachineLaunchGuardHarness.HoldMac(macOwnerRoot, macOwnerMarker, owner: true);
if (args is ["--mac-guard-probe", var macProbeRoot, var macProbeMarker, var macProbeFile])
    return MachineLaunchGuardHarness.ProbeMac(macProbeRoot, macProbeMarker, macProbeFile);

if (args is ["--analysis-memory-counter-control"])
    return AnalysisPhysicalMemoryNative.Control();

if (args is ["--analysis-quota-hold", var quotaProfile, var quotaBytes, var quotaSession])
    return AnalysisQuotaHold.Run(quotaProfile, quotaBytes, quotaSession);
if (args is ["--analysis-file-quota-hold", var fileQuotaProfile, var fileQuotaBytes, var fileQuotaSession, var fileQuotaParent])
    return AnalysisQuotaHold.Run(fileQuotaProfile, fileQuotaBytes, fileQuotaSession, fileQuotaParent);
if (args is ["--analysis-file-quota-init", var fileQuotaInitParent])
    return AnalysisQuotaHold.Initialize(fileQuotaInitParent);
if (args is ["--analysis-scratch-quarantine-hold", var quarantineProfile, var quarantineParent])
    return await AnalysisScratchQuarantineHold.RunAsync(quarantineProfile, quarantineParent);
if (args is ["--analysis-native-handle-probe", var handleProbeSource])
    return AnalysisNativeHandleProbe.Run(handleProbeSource);
if (args is ["--analysis-backend-close-probe", var backendProbeRoot])
    return await AnalysisBackendCloseProbe.RunAsync(backendProbeRoot);
if (args is ["--analysis-capacity-retirement-probe", var capacityProfile, var capacityMode, var capacityParent])
    return AnalysisCapacityRetirementProbe.Run(capacityProfile, capacityMode, capacityParent == "-" ? null : capacityParent);
if (args is ["--analysis-inventory-death", var inventoryParent, var inventoryBoundary])
    return await AnalysisInventoryDeath.RunAsync(inventoryParent, inventoryBoundary);

if (args is ["--analysis-scratch-vector", var recordText, var vectorParent])
    return ScratchScale.Run(int.Parse(recordText, System.Globalization.CultureInfo.InvariantCulture), vectorParent);
if (args is ["--analysis-scratch-paths", var pathText, var pathsParent])
    return ScratchPathScale.Run(int.Parse(pathText, System.Globalization.CultureInfo.InvariantCulture), pathsParent);
if (args is ["--analysis-sort-index", var sortText, var sortParent])
    return await ScratchSortScale.RunAsync(int.Parse(sortText, System.Globalization.CultureInfo.InvariantCulture), sortParent);
if (args is ["--analysis-indexed-graph", var graphText, var graphParent])
    return await ScratchGraphScale.RunAsync(int.Parse(graphText, System.Globalization.CultureInfo.InvariantCulture), graphParent);
if (args is ["--analysis-csv-scale", var csvCount, var csvShape, var csvParent])
    return await CsvReportScale.RunAsync(int.Parse(csvCount, System.Globalization.CultureInfo.InvariantCulture), csvShape, csvParent);

if (args is ["--analysis-scratch-hold", var scratchParent])
{
    // Only the test parent's fresh generated directory is admitted. The parent kills this exact child
    // after SCRATCH_READY, so no managed finally/Dispose runs. Windows adapter loading is test-only;
    // keeping it out of project references leaves this portable core harness free of Windows packages.
    AnalysisPrivateDirectory scratchDirectory = ScratchScale.Directory(scratchParent);
    var arena = new AnalysisScratchArena(scratchDirectory);
    arena.Append(new byte[128 * 1024]); var checkpoint = arena.Capture();
    Console.WriteLine("SCRATCH_READY"); Console.Out.Flush();
    Console.ReadLine(); GC.KeepAlive(checkpoint); GC.KeepAlive(arena);
    return 18; // A normal return cannot establish the crash-cleanup property.
}

if(args is ["--edit-storage-gate",var editRoot,var editNativeAssembly,var editMode])
    return EditStorageGateHarness.Run(editRoot,editNativeAssembly,editMode);

if(args is ["--edit-adoption-crash",var adoptionLegacyRoot,var adoptionNativeRoot,var adoptionNativeAssembly,var adoptionPoint,var adoptionMarker])
    return EditLegacyAdoptionCrashHarness.Run(adoptionLegacyRoot,adoptionNativeRoot,adoptionNativeAssembly,adoptionPoint,adoptionMarker);

if(args is ["--edit-creation-crash",var editCreationRoot,var editCreationAssembly,var editCreationMarker,var editCreationPoint])
    return EditCreationCrashHarness.Run(editCreationRoot,editCreationAssembly,editCreationMarker,editCreationPoint);

if (args.Length > 0 && args[0] == "--archive-test-medium")
    return await ArchiveTestMedium.Run(args[1..]);

if (args is ["--archive-test-token-groups", var tokenGroupsOutput])
    return ArchiveTestMedium.ProbeTokenGroups(tokenGroupsOutput);

if (args is ["--archive-stage-crash", var artifactRoot, var crashPoint, var nativeAssembly])
    return ArchiveStageCrash.Run(artifactRoot, crashPoint, nativeAssembly);

if (args is ["--archive-sidecar-crash", var sidecarRoot, var sidecarRole, var sidecarPoint, var sidecarAssembly])
    return ArchiveSidecarCrash.Run(sidecarRoot, sidecarRole, sidecarPoint, sidecarAssembly);

if (args is ["--archive-creation-crash", var creationRoot, var creationPoint, var creationAssembly, var creationProbe])
    return await ArchiveCreationCrash.Run(creationRoot, creationPoint, creationAssembly, creationProbe);

if (args is ["--archive-unix-exchange-crash", var exchangeRoot, var exchangePoint, var exchangeProbe])
    return await ArchiveUnixExchangeCrash.Run(exchangeRoot, exchangePoint, exchangeProbe);

if (args is ["--archive-unix-creation-crash", var unixCreationRoot, var unixCreationPoint, var unixCreationProbe])
    return await ArchiveUnixCreationCrash.Run(unixCreationRoot, unixCreationPoint, unixCreationProbe);

if (args is ["--archive-unix-update-discard-crash", var updateDiscardRoot, var updateDiscardPoint, var updateDiscardProbe])
    return await ArchiveUnixUpdateDiscardCrash.Run(updateDiscardRoot, updateDiscardPoint, updateDiscardProbe);

if (args is ["--archive-creation-cleanup-crash", var creationCleanupRoot, var creationCleanupPoint, var creationCleanupAssembly])
    return ArchiveCreationCleanupCrash.Run(creationCleanupRoot, creationCleanupPoint, creationCleanupAssembly);

if (args is ["--archive-content-crash", var contentRoot, var contentPoint, var contentAssembly, var contentProbe])
    return await ArchiveContentCrash.Run(contentRoot, contentPoint, contentAssembly, contentProbe);

if (args is ["--archive-content-recovery-crash", var recoveryRoot, var recoveryPoint, var recoveryAssembly])
    return ArchiveContentRecoveryCrash.Run(recoveryRoot, recoveryPoint, recoveryAssembly);

if (args is ["--archive-content-restore-crash", var restoreRoot, var restorePoint, var restoreAssembly])
    return await ArchiveContentRestorationCrash.Run(restoreRoot, restorePoint, restoreAssembly);

if (args is ["--archive-boundary-parent", var platformAssembly, var archiveProbe] && OperatingSystem.IsWindows())
{
    // Test-only crash host: deliberately load the platform adapter supplied by the native test without adding
    // a Windows dependency to the shared Core harness. This executable is never an application worker.
    if (!Path.IsPathFullyQualified(platformAssembly) || !Path.IsPathFullyQualified(archiveProbe)) return 64;
    var assembly = System.Runtime.Loader.AssemblyLoadContext.Default.LoadFromAssemblyPath(platformAssembly);
    var type = assembly.GetType("FileCat.Platform.Windows.Shell.ArchiveAppContainer", throwOnError: true)!;
    object worker = type.GetMethod("Start")!.Invoke(null, [archiveProbe, "archive-idle", TimeSpan.FromSeconds(30)])!;
    await using var lifetime = (IAsyncDisposable)worker;
    using var workerOutput = new StreamReader((Stream)type.GetProperty("Output")!.GetValue(worker)!);
    string? ready = await workerOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(15));
    int pid = (int)type.GetProperty("ProcessId")!.GetValue(worker)!;
    if (ready != pid.ToString(System.Globalization.CultureInfo.InvariantCulture)) return 65;
    Console.WriteLine(pid);
    Console.Out.Flush();
    Console.ReadLine(); // the native test kills this actual parent before normal disposal
    return 0;
}

if (args is ["--archive-proxy", var archiveNonceText, var archiveLengthText] &&
    Guid.TryParse(archiveNonceText, out var archiveNonce) && long.TryParse(archiveLengthText, out long archiveLength) && archiveLength is >= 0 and <= 1 << 20)
{
    using var archiveInputPipe = Console.OpenStandardInput();
    using var archiveOutputPipe = Console.OpenStandardOutput();
    var archiveReceive = new ArchiveWorkerProtocol(archiveNonce, 16 << 20);
    var archiveSend = new ArchiveWorkerProtocol(archiveNonce, 16 << 20);
    var archiveConnection = new ArchiveProxyConnection(request =>
    {
        archiveSend.Write(archiveOutputPipe, request.Kind, request.Payload);
        return archiveReceive.Read(archiveInputPipe);
    });
    using var archiveSourceProxy = new ArchiveProxyStream(archiveConnection, 0, archiveLength, archiveLength);
    using var archiveStageProxy = new ArchiveProxyStream(archiveConnection, ArchiveIoAuthority.StageId, 0, archiveLength, writable: true);
    archiveSourceProxy.CopyTo(archiveStageProxy, 64 << 10);
    archiveStageProxy.Position = 0;
    byte[] archiveVerifiedDigest = System.Security.Cryptography.SHA256.HashData(archiveStageProxy);
    archiveSend.Write(archiveOutputPipe, ArchiveWorkerMessage.Completed, archiveVerifiedDigest);
    return 0;
}

if (args is ["--matroska-depth"])
{
    const int depth = 5_000;
    var bytes = new byte[depth * 8];
    for (int i = 0; i < depth; i++)
    {
        int at = i * 8;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at, 4), 0x1A45DFA3);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at + 4, 4), 0x10000000u | (uint)((depth - i - 1) * 8));
    }
    var report = MediaInspector.Inspect(new MemoryContentSource("owned.mkv", bytes), CancellationToken.None);
    bool bounded = report?.Warnings.Any(w => w.ToString().Contains("nesting limit", StringComparison.Ordinal)) == true;
    Console.WriteLine($"bytes={bytes.Length} depth={depth} bounded={bounded} warnings={string.Join(" | ", report?.Warnings ?? [])}");
    return bounded ? 0 : 6;
}

if (args is ["--search-depth", var depthText] && int.TryParse(depthText, out int requestedDepth) && requestedDepth is >= 1 and <= 5_000)
{
    string ownedRoot = Path.Combine(Path.GetTempPath(), "filecat-owned-search-depth-" + Guid.NewGuid().ToString("N"));
    var created = new List<string>();
    try
    {
        string current = ownedRoot;
        for (int i = 0; i < requestedDepth; i++)
        {
            current = Path.Combine(current, "d");
            Directory.CreateDirectory(current);
            created.Add(current);
        }
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var results = new ResultSet("owned-depth", "owned-depth", "test");
        var session = new SearchSession(new SearchQuery { Roots = [ownedRoot] }, results);
        session.Run(cancel.Token);
        bool expectedComplete = requestedDepth <= SearchSession.MaxTraversalDepth;
        bool bounded = session.Finished && results.IsComplete == expectedComplete &&
            session.FoldersVisited == Math.Min(requestedDepth + 1, SearchSession.MaxTraversalDepth + 1);
        Console.WriteLine($"depth={requestedDepth} visited={session.FoldersVisited} complete={results.IsComplete} bounded={bounded}");
        return bounded ? 0 : 7;
    }
    finally
    {
        for (int i = created.Count - 1; i >= 0; i--)
            try { Directory.Delete(created[i]); } catch (IOException) { }
        try { Directory.Delete(ownedRoot); } catch (IOException) { }
    }
}

if (args is ["--job-depth"] or ["--job-depth", _] &&
    (args.Length == 1 || int.TryParse(args[1], out _)))
{
    int jobDepth = args.Length == 1 ? 520 : int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
    if (jobDepth is < 1 or > 520) return 15;
    // macOS's ordinary temporary path is long enough to hit PATH_MAX before a useful deep
    // fallback control. /tmp is an owned disposable base with the same local filesystem.
    string ownedRoot = Path.Combine(OperatingSystem.IsMacOS() ? "/tmp" : Path.GetTempPath(),
        "filecat-owned-job-depth-" + Guid.NewGuid().ToString("N"));
    string source = Path.Combine(ownedRoot, "source");
    string destination = Path.Combine(ownedRoot, "destination");
    var created = new List<string>();
    string current = source;
    try
    {
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        for (int i = 0; i < jobDepth; i++)
        {
            current = Path.Combine(current, "d");
            Directory.CreateDirectory(current);
            created.Add(current);
        }
        File.WriteAllText(Path.Combine(current, "end.txt"), "owned");
        var jobProviders = new ProviderRegistry();
        jobProviders.Register(new LocalFileSystemProvider());
        var manager = new JobManager(new PortableFileOperations(), jobProviders, Path.Combine(ownedRoot, "journal"));
        var copy = manager.Submit(new JobRequest
        {
            Kind = JobKind.Copy,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.Directory)],
            Destination = Location.FileSystem(destination),
        });
        var jobDeadline = DateTime.UtcNow.AddSeconds(60);
        while (!copy.State.IsFinished() && DateTime.UtcNow < jobDeadline) await Task.Delay(10);
        bool copyBounded = copy.State.IsFinished() && (jobDepth > 512
            ? copy.Issues.Any(i => i.Message.ToString().Contains("level copy limit", StringComparison.Ordinal))
            : copy.State == JobState.Completed);
        var delete = manager.Submit(new JobRequest
        {
            Kind = JobKind.Delete,
            Sources = [ItemRef.ForFileSystemPath(source, EntryKind.Directory)],
        });
        jobDeadline = DateTime.UtcNow.AddSeconds(60);
        while (!delete.State.IsFinished() && DateTime.UtcNow < jobDeadline) await Task.Delay(10);
        // This harness deliberately uses PortableFileOperations, exercising the recursive fallback
        // even on Windows; production Windows deletion uses its separate native bound adapter.
        bool deleteBounded = delete.State.IsFinished() && (jobDepth > 512
            ? delete.Issues.Any(i => i.Message.ToString().Contains("level delete limit", StringComparison.Ordinal))
            : delete.State == JobState.Completed && !Directory.Exists(source));
        Console.WriteLine($"depth={jobDepth} copy={copy.State} copyBounded={copyBounded} copyIssues={string.Join(" | ", copy.Issues.Select(i => i.Message))} delete={delete.State} deleteBounded={deleteBounded} deleteIssues={string.Join(" | ", delete.Issues.Select(i => i.Message))}");
        return copyBounded && deleteBounded ? 0 : 8;
    }
    finally
    {
        try { File.Delete(Path.Combine(current, "end.txt")); } catch (IOException) { }
        for (int i = created.Count - 1; i >= 0; i--)
            try { Directory.Delete(created[i]); } catch (IOException) { }
        try { Directory.Delete(ownedRoot, recursive: true); } catch (IOException) { }
    }
}

if (args is ["--undo-high-guard", var fixtureRoot] && WindowsTokenAuthority.IsHighIntegrity)
{
    string current = Path.Combine(fixtureRoot, "medium", "moved");
    string originalPath = Path.Combine(fixtureRoot, "protected", "moved");
    if (!Directory.Exists(originalPath) || Directory.Exists(current)) return 9;
    var fs = new PortableFileOperations();
    var guardProviders = new ProviderRegistry();
    guardProviders.Register(new LocalFileSystemProvider());
    var guardManager = new JobManager(fs, guardProviders, Path.Combine(fixtureRoot, "journals"));
    var move = guardManager.Submit(new JobRequest
    {
        Kind = JobKind.Move,
        Sources = [ItemRef.ForFileSystemPath(originalPath, EntryKind.Directory)],
        Destination = Location.FileSystem(Path.Combine(fixtureRoot, "medium")),
    });
    var guardDeadline = DateTime.UtcNow.AddSeconds(30);
    while (!move.State.IsFinished() && DateTime.UtcNow < guardDeadline) await Task.Delay(10);
    if (!move.CanUndo || !Directory.Exists(current)) return 10;
    File.WriteAllText(Path.Combine(fixtureRoot, "ready.txt"), "medium writer may replace the moved directory");
    guardDeadline = DateTime.UtcNow.AddSeconds(30);
    while (!File.Exists(Path.Combine(fixtureRoot, "done.txt")) && DateTime.UtcNow < guardDeadline) await Task.Delay(20);
    bool substitution = File.Exists(Path.Combine(current, "substituted.txt")) &&
        File.ReadAllText(Path.Combine(current, "substituted.txt")) == "MEDIUM-SUBSTITUTION";
    bool childEdit = File.Exists(Path.Combine(current, "original.txt")) &&
        File.ReadAllText(Path.Combine(current, "original.txt")) == "MEDIUM-EDIT";
    if (!substitution && !childEdit) return 11;
    using var guardClaim = move.TryReserveUndo();
    if (guardClaim is null) return 12;
    var undo = guardManager.SubmitUndo(guardClaim);
    guardDeadline = DateTime.UtcNow.AddSeconds(30);
    while (!undo.State.IsFinished() && DateTime.UtcNow < guardDeadline) await Task.Delay(10);
    var result = undo.UndoReport?.Outcomes;
    bool kept = Directory.Exists(current) && !Directory.Exists(originalPath) &&
        (substitution || childEdit) &&
        result?.Any(o => o.Outcome == UndoOutcomeKind.Kept && o.Reason.ToString().Contains("Elevated directory Undo is refused", StringComparison.Ordinal)) == true;
    Console.WriteLine($"high={WindowsTokenAuthority.IsHighIntegrity} moved={move.State} undo={undo.State} kept={kept} originalExists={Directory.Exists(originalPath)} result={string.Join(" | ", result?.Select(o => o.Reason) ?? [])}");
    return kept ? 0 : 13;
}

if (args is ["--list-network-guard", var server] && System.Net.IPAddress.TryParse(server, out _))
{
    string ownedRoot = Path.Combine(Path.GetTempPath(), "filecat-owned-list-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(ownedRoot);
    try
    {
        string unc = @"\\" + server + @"\filecat-owned\item.txt";
        string listSource = Path.Combine(ownedRoot, "source.lst");
        string sourceLink = Path.Combine(ownedRoot, "source-link.lst");
        string entryLink = Path.Combine(ownedRoot, "entry-link.txt");
        string local = Path.Combine(ownedRoot, "local.txt");
        File.WriteAllText(local, "LOCAL");
        File.CreateSymbolicLink(sourceLink, unc);
        File.CreateSymbolicLink(entryLink, unc);
        File.WriteAllText(listSource, unc + "\n" + entryLink + "\n" + local + "\n");
        var set = new ResultSet("owned-list", "owned-list", "test");
        bool directRefused = false, sourceRefused = false;
        try { ListFile.Load(unc, set, CancellationToken.None); }
        catch (IOException) { directRefused = true; }
        try { ListFile.Load(sourceLink, set, CancellationToken.None); }
        catch (IOException) { sourceRefused = true; }
        var outcome = ListFile.Load(listSource, set, CancellationToken.None);
        bool bounded = directRefused && sourceRefused && outcome.Added == 1 && outcome.Network == 2 && set.Count == 1;
        Console.WriteLine($"server={server} directRefused={directRefused} sourceRefused={sourceRefused} added={outcome.Added} unsafe={outcome.Network} bounded={bounded}");
        return bounded ? 0 : 14;
    }
    finally { Directory.Delete(ownedRoot, recursive: true); }
}

// The parent Core test or native VM acceptance owns this exact disposable root
// and kills only this child after the first dependent inverse rename.
// --app-layout puts the journal where FileCat's isolated --data profile reads it.
// No user files are selected here.
if (args.Length is not (1 or 2) || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]) ||
    (args.Length == 2 && args[1] != "--app-layout")) return 2;
string root = args[0];
string items = Directory.CreateDirectory(Path.Combine(root, "items")).FullName;
string journal = Directory.CreateDirectory(args.Length == 2
    ? Path.Combine(root, "data", "local", "journal")
    : Path.Combine(root, "journals")).FullName;
string marker = Path.Combine(root, "inverse-held.json");
string[] paths = [Path.Combine(items, "a.txt"), Path.Combine(items, "b.txt"), Path.Combine(items, "c.txt")];
for (int i = 0; i < paths.Length; i++) File.WriteAllText(paths[i], ((char)('A' + i)).ToString());

var files = new HoldFirstInverseMove(marker);
var providers = new ProviderRegistry();
providers.Register(new LocalFileSystemProvider());
var jobs = new JobManager(files, providers, journal);
var original = jobs.Submit(new JobRequest
{
    Kind = JobKind.Rename,
    Sources = paths.Select(path => ItemRef.ForFileSystemPath(path, EntryKind.File)).ToArray(),
    NewNames = ["b.txt", "c.txt", "a.txt"],
});
var deadline = DateTime.UtcNow.AddSeconds(20);
while (!original.State.IsFinished() && DateTime.UtcNow < deadline) await Task.Delay(10);
if (!original.CanUndo || !paths.Select(File.ReadAllText).SequenceEqual(["C", "A", "B"])) return 3;
using var claim = original.TryReserveUndo();
if (claim is null) return 4;
files.Hold = true;
var inverse = jobs.SubmitUndo(claim);
while (!inverse.State.IsFinished()) await Task.Delay(100);
return 5; // The parent must kill us while the inverse rename is held.

file sealed class HoldFirstInverseMove(string marker) : PortableFileOperations
{
    private int _held;
    public bool Hold { get; set; }

    public override void Move(string source, string destination, bool replaceExisting, bool writeThrough = false)
    {
        base.Move(source, destination, replaceExisting, writeThrough);
        if (!Hold || Interlocked.Exchange(ref _held, 1) != 0) return;
        // Publish only after the writer closes the file. The parent kills this
        // process as soon as the marker appears, including on Windows where an
        // in-progress WriteAllText denies concurrent reads.
        string pendingMarker = marker + ".writing";
        File.WriteAllText(pendingMarker, JsonSerializer.Serialize(new { source, destination }));
        File.Move(pendingMarker, marker);
        Thread.Sleep(TimeSpan.FromMinutes(2));
    }
}
