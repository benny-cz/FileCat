using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using FileCat.Core.Archives;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using FileCat.Core.State;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>
/// Durable per-job journal (plan §9.3, ADR-04 resolved as append-only). Each line is
/// <c>crc32 json</c>; a torn last line is detected and ignored on recovery. Durability is tiered:
/// intents before destructive or externally visible transitions are flushed to disk synchronously,
/// everything else is group-committed. The journal records intent and outcome; it is not undo.
/// </summary>
public sealed partial class JobJournal : IDisposable
{
    private readonly FileStream _stream;
    private readonly LinuxHeldJournalDirectory? _heldDirectory;
    private readonly string? _heldIdentity;
    private string? _manifestIdentity;
    private readonly object _lock = new();
    private int _pendingBatched;
    // A monotonic stamp: after a wall-clock step back, batched lines would wait unflushed for as long as the step.
    private long _lastFlush = System.Diagnostics.Stopwatch.GetTimestamp();
    private int _step;
    private bool _disposed;
    private bool _finished;
    private bool _manualRecovery;
    // A failed preparation whose own recorded objects an exact discard may still remove. Unlike _manualRecovery,
    // a completed discard of that transaction releases it; every other archive writer treats both alike.
    private bool _preparationHold;
    private bool Held => _manualRecovery || _preparationHold;
    private bool _archiveRecoveryOnly;
    private Action? _archiveRecoveryLeaseReview;
    private readonly ArchiveTransactionCollector _archiveTransactions = new();

    private JobJournal(string path, FileStream stream, LinuxHeldJournalDirectory? heldDirectory = null,
        string? heldIdentity = null)
    {
        Path = path;
        _stream = stream;
        _heldDirectory = heldDirectory;
        _heldIdentity = heldIdentity;
    }

    public string Path { get; }
    internal bool VerifyPathIdentity()
    {
        try
        {
            if (_heldDirectory is not null)
                _heldDirectory.VerifyFile(System.IO.Path.GetFileName(Path), _stream.SafeFileHandle, _heldIdentity!);
            if (OperatingSystem.IsWindows())
            {
                string? root = System.IO.Path.GetPathRoot(Path);
                return !PathUtil.IsUncPath(Path) && root is not null && new DriveInfo(root).DriveType == DriveType.Fixed &&
                    (File.GetAttributes(Path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
            }
            if (OperatingSystem.IsMacOS() && !SystemPrompts.IsLocalMacVolume(Path)) return false;
            var named = UnixFiles.Stat(Path);
            var held = UnixFiles.Stat(_stream.SafeFileHandle);
            return named is { IsRegular: true, LinkCount: 1 } actual && held?.Identity == actual.Identity &&
                (!OperatingSystem.IsLinux() || _heldDirectory is not null ||
                    JournalRecovery.IsLocalExt4(Path, _stream.SafeFileHandle));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }
    /// <summary>A temporary rename could not be reconciled; do not append an end record that hides recovery.</summary>
    public bool NeedsRecovery { get { lock (_lock) return Held || _pendingPermissionStep != 0 || _archiveTransactions.RequiresReview || _storageJournal?.NeedsRecovery == true; } }
    /// <summary>Keep this journal open when an operation left a temporary item that must be reviewed after restart.</summary>
    public void RequireRecovery() { lock (_lock) _manualRecovery = true; }
    /// <summary>A preparation failed before publication: keep the journal for review unless its exact discard completes.</summary>
    internal void RequirePreparationReview() { lock (_lock) _preparationHold = true; }

    /// <summary>
    /// Durably record the exact discard of an unpublished transaction. Permitted after a failed preparation (the
    /// preparation hold) but not after any other unresolved condition; a completed discard releases that hold.
    /// </summary>
    internal void ArchiveDiscard(ArchiveDiscardFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || _manualRecovery) throw Fault.New<InvalidOperationException>(JobsMsg.DiscardJournalRequiresFreshReviewText);
            if (_archiveRecoveryOnly) _archiveRecoveryLeaseReview?.Invoke();
            _archiveTransactions.ValidateNextDiscard(facts);
            try { Write(facts.ToJson(), sync: true); } catch { RequireRecovery(); throw; }
            _archiveTransactions.AcceptDiscard(facts);
            if (facts.IsResolved) _preparationHold = false;
        }
    }
    internal ArchiveDiscardFacts? CurrentArchiveDiscard(Guid nonce)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || _manualRecovery) throw Fault.New<InvalidOperationException>(JobsMsg.DiscardJournalRequiresFreshReviewText);
            if (_archiveRecoveryOnly) _archiveRecoveryLeaseReview?.Invoke();
            var facts = _archiveTransactions.CurrentDiscard(nonce);
            if (facts is not null) _archiveTransactions.RequireCurrentDiscard(facts);
            return facts;
        }
    }
    internal void RequireCurrentArchiveDiscard(ArchiveDiscardFacts facts)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || _manualRecovery) throw Fault.New<InvalidOperationException>(JobsMsg.DiscardJournalRequiresFreshReviewText);
            if (_archiveRecoveryOnly) _archiveRecoveryLeaseReview?.Invoke();
            _archiveTransactions.RequireCurrentDiscard(facts);
        }
    }
    /// <summary>The single transaction this live journal may discard: unpublished, without another recipe; else null.</summary>
    internal ArchiveTransactionFacts? DiscardableArchiveTransaction()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || _manualRecovery) return null;
            var snapshot = _archiveTransactions.Snapshot;
            if (snapshot.Problem is not null || snapshot.ContentUpdates.Count != 0 || snapshot.ExchangeUpdates.Count != 0 || snapshot.CreationCleanups.Count != 0)
                return null;
            var open = snapshot.Transactions.Where(facts => !facts.IsResolved && !snapshot.IsDiscardResolved(facts.Nonce)).ToArray();
            return open.Length == 1 && ArchiveDiscardFacts.IsDiscardable(open[0]) ? open[0] : null;
        }
    }

    /// <summary>
    /// Persist complete versioned archive facts before the corresponding visible mutation. An incomplete write keeps
    /// the journal unresolved. Terminal facts release only the archive hold, never another operation's recovery hold.
    /// </summary>
    public void ArchiveTransaction(ArchiveTransactionFacts facts)
    {
        if (_archiveRecoveryOnly) throw Fault.New<InvalidOperationException>(JobsMsg.RecoveryCannotRewriteArchivePreparationFactsText);
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.RecordVersion != ArchiveTransactionFacts.SchemaVersion)
            throw Fault.New<InvalidOperationException>(JobsMsg.LegacyArchiveFactsReadOnlyCreateText);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished) throw Fault.New<InvalidOperationException>(JobsMsg.FinishedJournalCannotStartAnotherArchiveText);
            _archiveTransactions.ValidateNext(facts);
            try { Write(facts.ToJson(), sync: true); }
            catch { RequireRecovery(); throw; }
            _archiveTransactions.Accept(facts);
        }
    }

    /// <summary>Durably record the separate same-object data recipe; never reinterpret replacement facts.</summary>
    internal void ArchiveContentUpdate(ArchiveContentUpdateFacts facts)
    {
        if (_archiveRecoveryOnly) throw Fault.New<InvalidOperationException>(JobsMsg.RecoveryRequiresItsOwnReconciliationRecordsText);
        ArgumentNullException.ThrowIfNull(facts);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished) throw Fault.New<InvalidOperationException>(JobsMsg.FinishedJournalCannotRecordArchiveContentText);
            _archiveTransactions.ValidateNextContent(facts);
            try { Write(facts.ToJson(), sync: true); }
            catch { RequireRecovery(); throw; }
            _archiveTransactions.AcceptContent(facts);
        }
    }
    internal void RequireCurrentArchiveContentUpdate(ArchiveContentUpdateFacts facts)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.ArchiveJournalRequiresReviewFinishedText);
            _archiveTransactions.RequireCurrentContent(facts);
        }
    }

    /// <summary>Durably record the Unix two-directory exchange recipe before each visible step.</summary>
    internal void ArchiveExchangeUpdate(ArchiveExchangeUpdateFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        // A retained recovery writer may only record observed outcomes and exact cleanup, never a new intent.
        if (_archiveRecoveryOnly && facts.Phase is ArchiveExchangeUpdatePhase.Reserved or ArchiveExchangeUpdatePhase.MetadataApplied or ArchiveExchangeUpdatePhase.ExchangeIntent)
            throw Fault.New<InvalidOperationException>(JobsMsg.RecoveryCannotRecordNewExchangeIntentText);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished) throw Fault.New<InvalidOperationException>(JobsMsg.FinishedJournalCannotRecordArchiveExchangeText);
            if (_archiveRecoveryOnly) _archiveRecoveryLeaseReview?.Invoke();
            _archiveTransactions.ValidateNextExchange(facts);
            try { Write(facts.ToJson(), sync: true); }
            catch { RequireRecovery(); throw; }
            _archiveTransactions.AcceptExchange(facts);
        }
    }
    internal ArchiveExchangeUpdateFacts CurrentArchiveExchangeUpdate(Guid nonce)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_archiveRecoveryOnly || _finished) throw Fault.New<InvalidOperationException>(JobsMsg.NoCurrentLiveArchiveExchangeWriterText);
            var facts = _archiveTransactions.CurrentExchange(nonce); _archiveTransactions.RequireCurrentExchange(facts); return facts;
        }
    }
    internal void RequireCurrentArchiveExchangeUpdate(ArchiveExchangeUpdateFacts facts)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.ArchiveJournalRequiresReviewFinishedText);
            _archiveTransactions.RequireCurrentExchange(facts);
        }
    }

    internal void ArchiveCreationCleanup(ArchiveCreationCleanupFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || _archiveRecoveryOnly && facts.Sequence == 1)
                throw Fault.New<InvalidOperationException>(JobsMsg.RecoveryCannotManufactureCreationCleanupCatalogText);
            _archiveTransactions.ValidateNextCreationCleanup(facts);
            try { Write(facts.ToJson(), sync: true); } catch { RequireRecovery(); throw; }
            _archiveTransactions.AcceptCreationCleanup(facts);
        }
    }
    internal void RequireCurrentArchiveCreationCleanup(ArchiveCreationCleanupFacts facts)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.CreationCleanupJournalRequiresFreshReviewText);
            _archiveRecoveryLeaseReview?.Invoke(); _archiveTransactions.RequireCurrentCreationCleanup(facts);
        }
    }

    internal ArchiveCreationCleanupFacts CurrentArchiveCreationCleanup(Guid nonce)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.CreationCleanupJournalRequiresFreshReviewText);
            _archiveRecoveryLeaseReview?.Invoke();
            var facts = _archiveTransactions.Snapshot.CreationCleanups.Single(facts => facts.Nonce == nonce);
            _archiveTransactions.RequireCurrentCreationCleanup(facts); return facts;
        }
    }

    internal void ArchiveContentCleanup(ArchiveContentCleanupFacts facts)
    {
        if (_archiveRecoveryOnly) throw Fault.New<InvalidOperationException>(JobsMsg.RecoveryCannotManufactureLiveCreatorCleanupText);
        ArgumentNullException.ThrowIfNull(facts);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished) throw Fault.New<InvalidOperationException>(JobsMsg.FinishedJournalCannotRecordArchiveCleanupText);
            _archiveTransactions.ValidateNextCleanup(facts);
            try { Write(facts.ToJson(), sync: true); } catch { RequireRecovery(); throw; }
            _archiveTransactions.AcceptCleanup(facts);
        }
    }
    internal void RequireCurrentArchiveContentCleanup(ArchiveContentCleanupFacts facts)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.ArchiveJournalRequiresReviewFinishedText);
            _archiveTransactions.RequireCurrentCleanup(facts);
        }
    }
    internal void ArchiveContentRecovery(ArchiveContentRecoveryFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_archiveRecoveryOnly || _finished) throw Fault.New<InvalidOperationException>(JobsMsg.RecoveryRequiresRetainedUnfinishedJournalWriterText);
            _archiveTransactions.ValidateNextRecovery(facts);
            try { Write(facts.ToJson(), sync: true); } catch { RequireRecovery(); throw; }
            _archiveTransactions.AcceptRecovery(facts);
        }
    }
    internal void RequireCurrentArchiveContentRecovery(ArchiveContentRecoveryFacts facts)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_archiveRecoveryOnly || _finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.NoCurrentWritableArchiveReconciliationScopeText);
            _archiveRecoveryLeaseReview?.Invoke(); _archiveTransactions.RequireCurrentRecovery(facts);
        }
    }

    internal void ArchiveContentRestoration(ArchiveContentRestorationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_archiveRecoveryOnly || _finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.RestorationRequiresRetainedUnfinishedArchiveText);
            _archiveTransactions.ValidateNextRestoration(facts);
            try { Write(facts.ToJson(), sync: true); } catch { RequireRecovery(); throw; }
            _archiveTransactions.AcceptRestoration(facts);
        }
    }

    internal ArchiveContentUpdateFacts CurrentArchiveContentUpdate(Guid nonce)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_archiveRecoveryOnly || _finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.NoCurrentLiveArchiveContentWriterText);
            var facts = _archiveTransactions.CurrentContent(nonce); _archiveTransactions.RequireCurrentContent(facts); return facts;
        }
    }

    internal void RequireCurrentArchiveTransaction(ArchiveTransactionFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.ArchiveJournalRequiresReviewFinishedText);
            _archiveTransactions.RequireCurrent(facts);
        }
    }
    internal ArchiveTransactionFacts CurrentArchiveTransaction(Guid nonce)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.ArchiveJournalRequiresReviewFinishedText);
            var facts = _archiveTransactions.Current(nonce); _archiveTransactions.RequireCurrent(facts); return facts;
        }
    }

    /// <summary>Records conservative creation evidence even after an IO failure set the manual recovery hold.
    /// This grants no filesystem action and does not clear that hold or restore current-snapshot mutation authority.</summary>
    internal ArchiveTransactionFacts RecordArchiveCreationReview(Guid nonce, bool claimAttempted)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_finished) throw Fault.New<InvalidOperationException>(JobsMsg.FinishedJournalCannotRecordArchiveReconciliationText);
            var facts = _archiveTransactions.Current(nonce);
            if (facts.Phase == ArchiveTransactionPhase.NeedsReview) { _manualRecovery = true; return facts; }
            var paths = facts.Sidecars.Select(s => s.Path).Append(facts.StagePath);
            if (claimAttempted) paths = paths.Append(facts.ArchivePath);
            var next = facts.AdvanceCreationPublication(ArchiveTransactionPhase.NeedsReview,
                unresolved: paths.Distinct(StringComparer.Ordinal).ToArray());
            // Before the claim nothing was published: the record lists only FileCat's own objects, so an exact discard may follow.
            ArchiveTransaction(next); if (claimAttempted) _manualRecovery = true; else _preparationHold = true; return next;
        }
    }

    /// <summary>The header lists this many sources; a job with more gets a manifest of all of them.</summary>
    public const int HeaderSampleSize = 64;

    /// <summary>Sources beyond this count are not listed durably (a rerun then needs a new selection).</summary>
    public const int ManifestLimit = 1_000_000;
    // A begin record can contain sixty-four long paths, but no single durable line should grow without bound.
    internal const int MaxJournalLineBytes = 4 * 1024 * 1024;

    /// <summary>Sidecar listing every source path of a large job, one per line (plan §9.3 durable manifest).</summary>
    [return: Technical]
    public static string ManifestPathOf(string journalPath) => journalPath + ".sources";

    public static JobJournal Create(string directory, Job job) => Create(directory, job, null);

    internal static JobJournal Create(string directory, Job job, Func<string, string, CancellationToken, StorageJournalFile>? createStorageJournal,
        Func<string, CancellationToken, PermissionJournalFile>? createPermissionJournal = null,
        LinuxHeldJournalDirectory? heldDirectory = null)
    {
        if (heldDirectory is not null && job.Kind == JobKind.StorageTransform)
            throw Fault.New<IOException>(JobsMsg.ThisTerminalJournalBindingDoesNotText);
        if (job.Kind == JobKind.StorageTransform) return CreateStorage(directory, job, createStorageJournal);
        if (job.Kind == JobKind.Permissions)
        {
            if (heldDirectory is not null)
            {
                if (!string.Equals(heldDirectory.VisiblePath, directory, StringComparison.Ordinal))
                    throw Fault.New<IOException>(JobsMsg.JournalDirectoryDiffersFromItsHeldText);
                heldDirectory.VerifyNamed();
            }
            var permissions = CreatePermissions(job, createPermissionJournal ??
                throw Fault.New<IOException>(JobsMsg.ProtectedPermissionsJournalUnavailableText));
            try { heldDirectory?.VerifyNamed(); return permissions; }
            catch { permissions.Dispose(); throw; }
        }
        // l10n: technical (the name of a journal file)
        string leaf = $"job-{job.CreatedUtc:yyyyMMddHHmmss}-{job.ShortId}.fcj";
        var path = System.IO.Path.Combine(directory, leaf);
        FileStream fs;
        string? heldIdentity = null;
        if (heldDirectory is null)
        {
            Directory.CreateDirectory(directory);
            fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.None);
        }
        else
        {
            if (!string.Equals(heldDirectory.VisiblePath, directory, StringComparison.Ordinal))
                throw Fault.New<IOException>(JobsMsg.JournalDirectoryDiffersFromItsHeldText);
            fs = heldDirectory.CreateNew(leaf, 4096, out var identity);
            heldIdentity = identity;
        }
        var j = new JobJournal(path, fs, heldDirectory, heldIdentity);
        try
        {
            var transferIntent = RecoverableTransferIntent.Capture(job.Request, out var transferIntentProblem);
            string[] sourceSample = job.Request.Sources.Take(HeaderSampleSize)
                .Select(source => source.FileSystemPath ?? source.ToString()).ToArray();
            var begin = new JsonObject
            {
                ["t"] = "begin",
                ["id"] = job.Id.ToString("N"),
                ["kind"] = job.Kind.ToString(),
                ["title"] = job.TitleText.ToEnglish(),
                ["titleText"] = job.TitleText.ToStored(),
                ["undoOf"] = job.Request.UndoPlan?.OriginalId.ToString("N"),
                ["created"] = job.CreatedUtc.ToString("O"),
                ["sources"] = new JsonArray(sourceSample.Select(source => (JsonNode)source).ToArray()),
                ["sourceCount"] = job.Request.Sources.Count,
                ["dest"] = job.Request.Destination?.Serialize(),
                ["newName"] = job.Request.NewName,
                ["transferIntent"] = transferIntent,
                ["transferIntentProblem"] = transferIntentProblem?.ToEnglish(),
            };
            if (transferIntentProblem is not null) begin["transferIntentProblemText"] = transferIntentProblem.ToStored();
            if (job.ContinuationParentId is { } parent)
            {
                begin["continuationVersion"] = 1;
                begin["continuationOf"] = parent;
                begin["continuationJournal"] = job.ContinuationParentJournal;
            }
            if (job.Request.ExpectedDestinationPath is not null) begin["copyReviewVersion"] = 1;
            if (job.Request.EditUpload is not null)
            {
                begin["editTargetDecision"] = job.Request.EditRecreateApproved ? "recreate-missing" : "replace-reviewed";
                if (job.Request.ExpectedTarget is { } expected)
                {
                    begin["editExpectedLength"] = expected.Length;
                    begin["editExpectedModifiedTicks"] = expected.ModifiedTicks;
                    begin["editExpectedSha256"] = job.Request.ExpectedTargetSha256;
                }
            }
            if (job.Request.Archive?.Profile is not null) begin["archiveJournalVersion"] = ArchiveTransactionFacts.SchemaVersion;
            if (job.Request.Archive is { MoveSources: true } move)
            { begin["archiveMoveSources"] = true; begin["archivePath"] = move.ArchivePath; }
            j.Write(begin, sync: true);
            int count = job.Request.Sources.Count;
            if (count > HeaderSampleSize && count <= ManifestLimit)
                j._manifestIdentity = WriteManifest(ManifestPathOf(path), job.Request.Sources, heldDirectory);
            job.SetSourceSample(sourceSample);
            return j;
        }
        catch { j.Dispose(); throw; }
    }

    /// <summary>
    /// Writes every file-system source path, durably, once. Captured selections are read in bulk. Anything that
    /// cannot be listed exactly (items without a path, names with line breaks) leaves no manifest at all.
    /// </summary>
    private static string? WriteManifest(string manifest, IReadOnlyList<ItemRef> sources,
        LinuxHeldJournalDirectory? heldDirectory)
    {
        string? identity = null;
        try
        {
            using (var fs = heldDirectory is null
                ? new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16)
                : heldDirectory.CreateNew(System.IO.Path.GetFileName(manifest), 1 << 16, out identity))
            {
                using (var writer = new StreamWriter(fs, new UTF8Encoding(false), 1 << 16, leaveOpen: true))
                {
                    if (sources is Listing.SelectionSnapshot snapshot)
                    {
                        if (!snapshot.TryWritePaths(writer)) throw Fault.New<InvalidDataException>(JobsMsg.SourcesWithoutOneFolderText);
                    }
                    else
                    {
                        foreach (var s in sources)
                        {
                            if (s.FileSystemPath is not { } p || p.AsSpan().IndexOfAny('\r', '\n') >= 0) throw Fault.New<InvalidDataException>(JobsMsg.NotListableText);
                            writer.WriteLine(p);
                        }
                    }
                }
                fs.Flush(flushToDisk: true);
            }
            return identity;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException)
        {
            try
            {
                if (heldDirectory is null) File.Delete(manifest);
                else if (identity is not null)
                    heldDirectory.DeleteIfExact(System.IO.Path.GetFileName(manifest), identity);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (heldDirectory is not null) throw;
            return null;
        }
    }

    /// <summary>Records an intent durably before the transition happens; returns the step number.</summary>
    public int Intent(string op, string path, string? target = null, string? staged = null) => Intent(op, path, target, staged, durable: true);

    /// <summary>
    /// Records an intent. Setting <paramref name="durable"/> flushes it to disk before returning. For a batch of
    /// destructive intents, write each with <paramref name="durable"/> set to false and call <see cref="Flush"/>
    /// before the first mutation.
    /// </summary>
    public int Intent(string op, string path, string? target, string? staged, bool durable)
    {
        int n = Interlocked.Increment(ref _step);
        Write(new JsonObject { ["t"] = "intent", ["n"] = n, ["op"] = op, ["path"] = path, ["target"] = target, ["staged"] = staged }, sync: durable);
        return n;
    }

    /// <summary>Persist the exact recovery name before a reviewed destination is retired from its original name.</summary>
    public void ReplacementRecovery(int step, string recoveryPath) =>
        Write(new JsonObject { ["t"] = "replacement-recovery", ["n"] = step, ["path"] = recoveryPath }, sync: true);

    /// <summary>
    /// Records that <paramref name="path"/> is renamed to <paramref name="target"/> through the temporary name
    /// <paramref name="via"/> (bulk renames of chains and swaps). Batched: the caller flushes once before the first move,
    /// so after a crash recovery can finish every rename that was under way (<see cref="JournalRecovery.FinishRenames"/>).
    /// </summary>
    public int RenameVia(string path, string target, string via)
    {
        int n = Interlocked.Increment(ref _step);
        Write(new JsonObject { ["t"] = "intent", ["n"] = n, ["op"] = RenameViaOp, ["path"] = path, ["target"] = target, ["via"] = via }, sync: false);
        return n;
    }

    [Technical]
    public const string RenameViaOp = "rename-via";
    [Technical]
    internal const string ReviewedAnalysisCopyOp = "analysis-copy-new";
    [Technical]
    public const string LegacyZipUpdateOp = "zip-update";

    /// <summary>Makes every record written so far durable (one flush for a batch of intents).</summary>
    public void Flush()
    {
        lock (_lock)
        {
            if (_disposed) return;
            VerifyHeldName();
            _stream.Flush(flushToDisk: true);
            VerifyHeldName();
            _pendingBatched = 0;
            _lastFlush = System.Diagnostics.Stopwatch.GetTimestamp();
        }
    }

    public void Done(int step, StepOutcome outcome, [Technical] string? message = null) =>
        Write(new JsonObject { ["t"] = "done", ["n"] = step, ["outcome"] = outcome.ToString(), ["msg"] = message }, sync: false);

    /// <summary>Directory that may hold staged files of this job (for orphan cleanup after a crash).</summary>
    public void StagingDirectory(string directory) =>
        // Durable once per directory, so recovery can always find staged leftovers of batched copies.
        Write(new JsonObject { ["t"] = "stagedir", ["path"] = directory }, sync: true);

    /// <summary>
    /// Durable once per destination folder that receives direct (unstaged) copies: after a crash, recovery compares the
    /// files the job created there with their sources to find incomplete copies (plan §9.3 per-directory progress).
    /// </summary>
    public void Fill(string sourceDirectory, string destinationDirectory) =>
        Write(new JsonObject { ["t"] = "fill", ["src"] = sourceDirectory, ["dst"] = destinationDirectory }, sync: true);

    internal void CopyArtifactCreated(string source, string destination, string artifact, string identity,
        string? birthStamp, long? expectedLength) =>
        Write(new JsonObject
        {
            ["t"] = "copy-artifact", ["v"] = birthStamp is not null && expectedLength is >= 0 ? 2 : 1,
            ["src"] = source, ["dst"] = destination, ["path"] = artifact, ["identity"] = identity,
            ["birth"] = birthStamp, ["length"] = expectedLength,
        }, sync: true);

    /// <summary>Windows file-ID and creation-time observation; only a later native claim may authorize cleanup.</summary>
    internal void WindowsCopyArtifactCreated(string source, string destination, string artifact, string identity,
        string creationTime, long expectedLength)
    {
        if (creationTime.Length != 16 || !creationTime.All(char.IsAsciiHexDigit) || expectedLength < 0)
            throw Fault.New<IOException>(JobsMsg.CreatedWindowsCopyOutputHasNoText);
        Write(new JsonObject
        {
            ["t"] = "copy-artifact", ["v"] = 3,
            ["src"] = source, ["dst"] = destination, ["path"] = artifact, ["identity"] = identity,
            ["birth"] = creationTime, ["length"] = expectedLength,
        }, sync: true);
    }

    /// <summary>An unnamed Linux stage has no recoverable path; its inode disappears when the last descriptor closes.</summary>
    internal void CopyAnonymousArtifactCreated(string source, string destination, string identity) =>
        Write(new JsonObject
        {
            ["t"] = "copy-anonymous", ["v"] = 1, ["src"] = source, ["dst"] = destination,
            ["identity"] = identity,
        }, sync: true);

    internal void CopyDestinationDirectoryCreated(string path, string identity) =>
        Write(new JsonObject { ["t"] = "copy-directory", ["v"] = 1, ["path"] = path, ["identity"] = identity }, sync: true);

    public void Note([Technical] string message) => Write(new JsonObject { ["t"] = "note", ["msg"] = message }, sync: false);

    /// <summary>Ends the journal. The summary is kept in English and in the form that another language reads.</summary>
    /// <param name="named">The state whose name the summary is, when there was nothing else to say.</param>
    public void Finish(JobState state, LocalizedText summary, JobState? named = null) => Finish(JournalRecovery.EndRecord(state.ToString(), summary, named));

    /// <summary>Ends the journal with a summary that exists in English alone.</summary>
    public void Finish(JobState state, [Technical] string summary) => Finish(JournalRecovery.EndRecord(state.ToString(), summary));

    private void Finish(JsonObject end)
    {
        if (_storageJournal is not null) throw Fault.New<InvalidOperationException>(JobsMsg.StorageHistoryRequiresItsTypedSummaryText);
        lock (_lock)
        {
            if (NeedsRecovery) throw Fault.New<IOException>(JobsMsg.UnresolvedArchiveTemporaryItemTransactionCannotText);
            if (_verifyPermissionFile is not null) WritePermission(end);
            else Write(end, sync: true);
            _finished = true;
            // A job that ended needs no rerun: its manifest goes with it.
            if (!_archiveRecoveryOnly)
                try
                {
                    if (_heldDirectory is null) File.Delete(ManifestPathOf(Path));
                    else if (_manifestIdentity is not null)
                        _heldDirectory.DeleteIfExact(System.IO.Path.GetFileName(ManifestPathOf(Path)), _manifestIdentity);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void VerifyHeldName()
    {
        _heldDirectory?.VerifyFile(System.IO.Path.GetFileName(Path), _stream.SafeFileHandle, _heldIdentity!);
    }

    private void Write(JsonObject record, bool sync)
    {
        if (_storageJournal is not null) throw Fault.New<InvalidOperationException>(JobsMsg.GenericRecordsCannotAppendedToStorageText);
        if (_archiveRecoveryOnly && record["t"]?.GetValue<string>() is not ("archive-content-recovery" or "archive-content-restoration" or "archive-creation-cleanup" or "archive-exchange-update" or "archive-discard" or "end"))
            throw Fault.New<InvalidOperationException>(JobsMsg.ThisRetainedRecoveryWriterOnlyAppendsText);
        var json = record.ToJsonString();
        var bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > MaxJournalLineBytes - 10)
            throw Fault.New<IOException>(JobsMsg.JobJournalRecordTooLargeToText);
        var crc = Crc32.HashToUInt32(bytes);
        var line = Encoding.UTF8.GetBytes($"{crc:x8} {json}\n");
        lock (_lock)
        {
            if (_disposed) return;
            VerifyHeldName();
            _archiveRecoveryLeaseReview?.Invoke();
            if (_archiveRecoveryOnly && _stream.Length > ArchiveWritePolicy.MaxMetadataBytes - line.Length)
                throw Fault.New<IOException>(JobsMsg.RetainedRecoveryJournalExceedsItsPhysicalText);
            _stream.Write(line);
            _pendingBatched++;
            if (sync || _pendingBatched >= 256 || System.Diagnostics.Stopwatch.GetElapsedTime(_lastFlush) > TimeSpan.FromMilliseconds(500))
            {
                _stream.Flush(flushToDisk: sync);
                VerifyHeldName();
                _archiveRecoveryLeaseReview?.Invoke();
                _pendingBatched = 0;
                _lastFlush = System.Diagnostics.Stopwatch.GetTimestamp();
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try { _stream.Flush(flushToDisk: true); }
            catch (IOException) { _storageJournal?.Fault(); if (_storageJournal is not null || _verifyPermissionFile is not null) throw; }
            finally
            {
                try { _stream.Dispose(); }
                finally
                {
                    _storageJournal?.Dispose();
                    Interlocked.Exchange(ref _storageWriterCharge, null)?.Dispose();
                    Interlocked.Exchange(ref _permissionFileOwner, null)?.Dispose();
                }
            }
        }
    }

    // ---- Recovery ------------------------------------------------------------------------------------------

    public static IReadOnlyList<JournalRecord> ReadAll(string path) => ReadRecords(path).ToList();

    /// <summary>CRC-checked records are yielded one at a time so recovery does not retain completed steps.</summary>
    internal static IEnumerable<JournalRecord> ReadRecords(string path, Action? damagedRecord = null)
        => ReadRecords(ReadBoundedLines(path), damagedRecord);

    /// <summary>Parse the already claimed journal descriptor; a pathname reopen could select another file.</summary>
    internal static IReadOnlyList<JournalRecord> ReadHeldRecords(FileStream held, out bool damaged)
    {
        if (!held.CanRead || !held.CanSeek) throw Fault.New<IOException>(JobsMsg.ReadableHeldJournalRequiredText);
        held.Position = 0;
        bool bad = false;
        var records = ReadRecords(ReadBoundedLines(held, requireTerminated: true), () => bad = true).ToArray();
        held.Position = held.Length;
        damaged = bad;
        return records;
    }

    private static IEnumerable<JournalRecord> ReadRecords(IEnumerable<string> lines, Action? damagedRecord)
    {
        foreach (var line in lines)
        {
            // A torn line (crash mid-write) fails its checksum and is skipped; records appended later by
            // recovery still count.
            int sp = line.IndexOf(' ');
            if (sp != 8) { if (line.Length != 0) damagedRecord?.Invoke(); continue; }
            var json = line[(sp + 1)..];
            if (!uint.TryParse(line.AsSpan(0, 8), System.Globalization.NumberStyles.HexNumber, null, out var crc)) { damagedRecord?.Invoke(); continue; }
            if (Crc32.HashToUInt32(Encoding.UTF8.GetBytes(json)) != crc) { damagedRecord?.Invoke(); continue; }
            JsonObject? node;
            try { node = JsonNode.Parse(json) as JsonObject; _ = node?.Count; }
            catch (Exception ex) when (ex is JsonException or ArgumentException) { damagedRecord?.Invoke(); continue; }
            if (node is not null && node["t"] is JsonValue tag && tag.TryGetValue<string>(out var type) && !string.IsNullOrEmpty(type))
                yield return new JournalRecord(node);
            else damagedRecord?.Invoke();
        }
    }

    /// <summary>Read one durable UTF-8 record at a time without allowing a damaged line to consume arbitrary memory.</summary>
    internal static IEnumerable<string> ReadBoundedLines(string path)
    {
        using var input = OperatingSystem.IsWindows()
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024)
            : new FileStream(OpenUnixRegularFile(path), FileAccess.Read, 64 * 1024);
        foreach (var line in ReadBoundedLines(input, requireTerminated: false)) yield return line;
    }

    /// <summary>Read a held source manifest only when every line ended durably.</summary>
    internal static IReadOnlyList<string> ReadHeldManifest(FileStream held)
    {
        held.Position = 0;
        var sources = new List<string>();
        foreach (string source in ReadBoundedLines(held, requireTerminated: true))
        {
            if (sources.Count >= ManifestLimit)
                throw Fault.New<InvalidDataException>(JobsMsg.SourceManifestExceedsItsRecoveryInputText);
            sources.Add(source);
        }
        return sources;
    }

    private static IEnumerable<string> ReadBoundedLines(Stream input, bool requireTerminated)
    {
        var chunk = new byte[64 * 1024];
        var line = new ArrayBufferWriter<byte>(1024);
        bool first = true;
        int read;
        while ((read = input.Read(chunk)) != 0)
        {
            for (int i = 0; i < read; i++)
            {
                byte value = chunk[i];
                if (value == (byte)'\n')
                {
                    string text = DecodeLine(line, first, requireTerminated);
                    first = false;
                    line.Clear();
                    yield return text;
                }
                else
                {
                    if (line.WrittenCount >= MaxJournalLineBytes)
                        throw Fault.New<IOException>(JobsMsg.JobJournalLineExceedsItsRecoveryText);
                    line.GetSpan(1)[0] = value;
                    line.Advance(1);
                }
            }
        }
        if (line.WrittenCount != 0)
        {
            if (requireTerminated) throw Fault.New<IOException>(JobsMsg.RetainedArchiveJournalHasIncompleteFinalText);
            yield return DecodeLine(line, first);
        }
    }

    private static string DecodeLine(ArrayBufferWriter<byte> line, bool first, bool strict = false)
    {
        ReadOnlySpan<byte> bytes = line.WrittenSpan;
        if (bytes.Length > 0 && bytes[^1] == (byte)'\r') bytes = bytes[..^1];
        if (first && bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            bytes = bytes[3..];
        return (strict ? new UTF8Encoding(false, true) : Encoding.UTF8).GetString(bytes);
    }

    /// <summary>Consumes an already-bound exclusive native writer. This never reopens the display path.</summary>
    internal static JobJournal ReopenArchiveRecovery(string displayPath, FileStream retained, string expectedSha256, Action reviewLease, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(retained); ArgumentNullException.ThrowIfNull(reviewLease);
        try
        {
            ArchiveTransactionFacts.ValidatePath(displayPath); ArchiveWritePolicy.ValidateDigest(expectedSha256);
            if (!retained.CanRead || !retained.CanWrite || !retained.CanSeek || retained.Length is <= 0 or > ArchiveWritePolicy.MaxMetadataBytes)
                throw Fault.New<IOException>(JobsMsg.ExclusiveBoundedRegularArchiveJournalRequiredText);
            reviewLease(); string before = Hash(); if (before != expectedSha256) throw Fault.New<IOException>(JobsMsg.ArchiveJournalChangedSinceReviewText);
            var journal = new JobJournal(displayPath, retained) { _archiveRecoveryOnly = true, _archiveRecoveryLeaseReview = reviewLease };
            retained.Position = 0; bool began = false, damaged = false; int count = 0;
            foreach (var record in ReadRecords(ReadBoundedLines(retained, requireTerminated: true), () => damaged = true))
            {
                ct.ThrowIfCancellationRequested(); if (++count > 4096) throw Fault.New<IOException>(JobsMsg.ArchiveRecoveryHistoryExceedsItsRecordText);
                if (record.Type == "begin")
                { if (began || record.Get("kind") != nameof(JobKind.ArchiveUpdate)) throw Fault.New<IOException>(JobsMsg.UnfinishedStandaloneArchiveJournalRequiredText); began = true; }
                else if (!record.Type.StartsWith("archive-", StringComparison.Ordinal) && record.Type != "note")
                    throw Fault.New<IOException>(JobsMsg.MixedFinishedJournalRecoveryRequiresSeparateText);
                journal._archiveTransactions.Read(record.Type, record.Node);
            }
            if (!began || damaged || !journal._archiveTransactions.Snapshot.HasRecords || journal._archiveTransactions.Snapshot.Problem is not null)
                throw Fault.New<IOException>(JobsMsg.ArchiveRecoveryJournalIncompleteDamagedText);
            reviewLease(); if (Hash() != before) throw Fault.New<IOException>(JobsMsg.ArchiveJournalChangedDuringRetainedReviewText);
            retained.Position = retained.Length; return journal;

            string Hash()
            {
                retained.Position = 0; long length = retained.Length, consumed = 0;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); byte[] buffer = new byte[128 * 1024];
                for (int read; (read = retained.Read(buffer)) != 0;)
                { ct.ThrowIfCancellationRequested(); consumed = checked(consumed + read); if (consumed > ArchiveWritePolicy.MaxMetadataBytes) throw Fault.New<IOException>(JobsMsg.ArchiveJournalGrewBeyondItsBoundText); hash.AppendData(buffer, 0, read); }
                if (consumed != length || retained.Length != length) throw Fault.New<IOException>(JobsMsg.ArchiveJournalLengthChangedDuringReviewText);
                return Convert.ToHexString(hash.GetHashAndReset());
            }
        }
        catch { retained.Dispose(); throw; }
    }

    internal ArchiveTransactionRecovery RetainedArchiveRecovery()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_archiveRecoveryOnly || _finished || Held) throw Fault.New<InvalidOperationException>(JobsMsg.NoCurrentRetainedArchiveRecoveryWriterText);
            _archiveRecoveryLeaseReview?.Invoke(); return _archiveTransactions.Snapshot;
        }
    }

    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(int fd, int operation);

    internal static SafeFileHandle OpenUnixRegularFile(string path) => UnixFiles.OpenRegularFileForRead(path);

    internal static bool UnixJournalInUse(string path)
    {
        using var handle = OpenUnixRegularFile(path);
        int fd = (int)handle.DangerousGetHandle();
        // The .NET FileStream writer's shared lock conflicts with this exclusive nonblocking lock on
        // both supported Unix systems. Refuse on any lock error rather than reviewing a possibly live job.
        if (Flock(fd, 2 | 4) != 0) return true; // LOCK_EX | LOCK_NB
        Flock(fd, 8); // LOCK_UN; closing the handle also releases it.
        return false;
    }
}

public sealed class JournalRecord(JsonObject node)
{
    public JsonObject Node { get; } = node;
    public string Type => Get("t") ?? string.Empty;
    public string? Get(string key) => Node[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    public int Step => Node["n"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 0;
}

/// <summary>An interrupted job. Sources is a bounded sample; SourceCount is the full count.</summary>
/// <param name="Title">The title that the journal holds, in English: it identifies the job. A window shows <see cref="TitleText"/>.</param>
public sealed record InterruptedJob(string JournalPath, string Kind, [Technical] string Title, DateTime CreatedUtc,
    IReadOnlyList<string> Sources, string? Destination, IReadOnlyList<PendingIntent> OpenIntents, IReadOnlyList<string> StagingDirectories, int CompletedSteps, int SourceCount)
{
    private readonly LocalizedText? _titleText;

    /// <summary>The title for people, in the language of this run of FileCat.</summary>
    public LocalizedText TitleText { get => _titleText ?? LocalizedText.FromStored(null, Title); init => _titleText = value; }

    /// <summary>The same job under another title, in both forms.</summary>
    public InterruptedJob Titled(LocalizedText title) => this with { Title = title.ToEnglish(), TitleText = title };

    /// <summary>Durable begin-record ID; a recovery action must not adopt a different journal at this name.</summary>
    public string? JournalId { get; init; }
    /// <summary>A predecessor already assigned a continuation child; never submit another from this snapshot.</summary>
    public bool ContinuationReserved { get; init; }
    public string? ContinuationChildId { get; init; }
    public string? ContinuationParentId { get; init; }
    /// <summary>A torn or unsupported record prevents reconstruction of continuation authority.</summary>
    public bool JournalDamaged { get; init; }
    public IReadOnlyList<CopyArtifactReceipt> CopyArtifacts { get; init; } = [];
    public bool CopyArtifactsCut { get; init; }
    public IReadOnlyList<CopyAnonymousReceipt> AnonymousCopies { get; init; } = [];
    public bool AnonymousCopiesCut { get; init; }
    public IReadOnlyList<CopyDirectoryReceipt> CopyDirectories { get; init; } = [];
    public bool CopyDirectoriesCut { get; init; }
    public bool CopyReceiptsInvalid { get; init; }
    public IReadOnlyList<CopyCleanupPending> CopyCleanupPending { get; init; } = [];
    public bool CopyCleanupPendingCut { get; init; }
    public bool IsReviewedLocalCopy { get; init; }
    /// <summary>Manager-scoped storage evidence name. JournalPath is then a bounded row key, not a user-file path.</summary>
    public string? StorageJournalLeaf { get; init; }
    public bool IsStorageTransform => Kind == nameof(JobKind.StorageTransform) || StorageJournalPolicy.IsCandidate(JournalPath);
    public bool HasLegacyZipRecovery => OpenIntents.Any(intent => intent.Operation == JobJournal.LegacyZipUpdateOp);
    /// <summary>Archive facts requiring their own object-bound review; generic stage cleanup cannot resolve these.</summary>
    public ArchiveTransactionRecovery ArchiveTransactions { get; init; } = new([], false, null);
    /// <summary>Folders that received direct copies (source folder, destination folder), bounded.</summary>
    public IReadOnlyList<FillDirectory> FillDirectories { get; init; } = [];

    /// <summary>The journal named more such folders than <see cref="FillDirectories"/> holds: some were not checked.</summary>
    public bool FillDirectoriesCut { get; init; }

    /// <summary>The manifest listing every source, when the job had more than the header lists.</summary>
    public string? ManifestPath { get; init; }

    /// <summary>Every source path is known: from the header when it lists them all, otherwise from the manifest.</summary>
    public bool SourcesKnown => SourceCount > 0 && SourceCount <= JobJournal.ManifestLimit && (SourceCount == Sources.Count || ManifestPath is not null);

    /// <summary>Complete original local transfer semantics, independent of today's settings and saved filters.</summary>
    public RecoverableTransferIntent? TransferIntent { get; init; }

    /// <summary>A legacy header may record the new name even though other transfer choices are missing.</summary>
    public string? NewName { get; init; }

    public LocalizedText? TransferIntentProblem { get; init; }

    /// <summary>
    /// Whether <see cref="TransferIntentProblem"/> already tells the user to review a new transfer. Every problem does but
    /// the two about a continuation, which ask to look at its journals first.
    /// </summary>
    public bool AdvisesNewTransfer { get; init; }

    public bool IsReviewedAnalysisCopy => Kind == nameof(JobKind.ReviewedAnalysisCopy);
    public bool IsPermissions => Kind == nameof(JobKind.Permissions);
    public InterruptedPermissionReview? PermissionReview { get; init; }
    public IReadOnlyList<ReviewedAnalysisCopyReceipt> ReviewedCopyReceipts { get; init; } = [];
    public bool CanContinueTransfer => !ContinuationReserved && !JournalDamaged && !IsStorageTransform && !IsReviewedAnalysisCopy && !IsReviewedLocalCopy &&
        !IsPermissions && SourcesKnown && TransferIntent is { } intent && intent.Matches(this);
}

/// <summary>Durable creation evidence for inspection. Recovery still needs live ownership and a guarded mutation.</summary>
public sealed record CopyArtifactReceipt(string Source, string Destination, string Artifact, string Identity,
    string? BirthStamp = null, long? ExpectedLength = null);
public sealed record CopyAnonymousReceipt(string Source, string Destination, string Identity);
public sealed record CopyDirectoryReceipt(string Path, string Identity);
public sealed record CopyCleanupPending(string Artifact, string Quarantine, string Identity, string BirthStamp);

/// <summary>Historical evidence. A copy intent with no outcome does not establish publication.</summary>
public sealed record ReviewedAnalysisCopyReceipt(int Step, string Source, string Destination, StepOutcome? Outcome);

public sealed record FillDirectory(string Source, string Destination);

/// <summary>
/// A file an interrupted direct copy provably left incomplete: shorter than <paramref name="Source"/> and holding exactly
/// its first bytes. Size, times and the complete partial-file hash are those seen at the review; deletion checks
/// them again. A legacy metadata-only review cannot authorize deletion.
/// </summary>
public sealed record IncompleteCopy(string Path, string Source, long Length, DateTime ModifiedUtc, DateTime CreatedUtc,
    string? ContentSHA256)
{
    public IncompleteCopy(string Path, string Source, long Length, DateTime ModifiedUtc, DateTime CreatedUtc)
        : this(Path, Source, Length, ModifiedUtc, CreatedUtc, null) { }

    public void Deconstruct(out string Path, out string Source, out long Length, out DateTime ModifiedUtc, out DateTime CreatedUtc)
        => (Path, Source, Length, ModifiedUtc, CreatedUtc) = (this.Path, this.Source, this.Length, this.ModifiedUtc, this.CreatedUtc);
}

/// <param name="Incomplete">Copies cut short by the interruption: they may be deleted.</param>
/// <param name="Differing">Files the job may have created that differ from their source in any other way (changed since,
/// or copied from a source that changed): never deleted by recovery, only named.</param>
/// <param name="LimitReached">Not every file was checked or listed: more were found than the limit, or the journal named
/// more folders than recovery reads.</param>
public sealed record CopyReview(IReadOnlyList<IncompleteCopy> Incomplete, IReadOnlyList<string> Differing, bool LimitReached);

/// <summary>An intent recorded without an outcome: reality must be inspected before anything is replayed.</summary>
public sealed record PendingIntent(int Step, string Operation, string Path, string? Target, string? Staged)
{
    /// <summary>The temporary name of a <see cref="JobJournal.RenameViaOp"/> step.</summary>
    public string? Via { get; init; }
    public string? RecoveryPath { get; init; }
}

public static partial class JournalRecovery
{
    /// <summary>
    /// Staged files are named ".fc-{job}-{n}.tmp". No '~': .NET expands any path with one as a possible 8.3 short name,
    /// which cost about 0.2 ms per file operation on Windows.
    /// </summary>
    [Technical]
    public const string StagedPrefix = ".fc-";

    /// <summary>The prefix earlier versions staged with; their leftovers are still recognized.</summary>
    [Technical]
    public const string LegacyStagedPrefix = ".~fc-";

    /// <summary>Finds interrupted jobs without modifying journals or their source manifests.</summary>
    public static IReadOnlyList<InterruptedJob> Scan(string directory, int keepFinished = 200, TimeSpan? maxAge = null, bool prune = false)
    {
        // Retention must claim each exact journal and its sidecars before deletion. The old pathname-based
        // pruning option cannot prove that ownership, so reject it until an owned retention path exists.
        if (prune) throw Fault.New<NotSupportedException>(JobsMsg.JournalPruningRequiresExclusiveRetentionClaimText);
        var result = new List<InterruptedJob>();
        // The journals are the ordinary account's: an administrator window, or root (I655), reviews, prunes and acts on none.
        if (ProcessAuthority.IsElevatedOrRoot) return result;
        if (!Directory.Exists(directory)) return result;
        // Storage candidates are classified before legacy materialization/parsing/deletion. Their bounded discovery
        // is separate, including when the first record is damaged or absent.
        var files = Directory.EnumerateFiles(directory, "job-*.fcj").Where(p => !StorageJournalPolicy.IsCandidate(p))
            .Select(p => new FileInfo(p)).OrderByDescending(f => f.Name).ToList();
        foreach (var f in files)
        {
            // A job still running, here or in another FileCat on the same profile, is not interrupted: nothing of it may be
            // reviewed, deleted, renamed or closed (DPI P04), nor its journal pruned.
            if (InUse(f.FullName)) continue;
            JournalRecord? begin = null;
            bool ended = false;
            int completed = 0;
            var open = new Dictionary<int, PendingIntent>();
            Dictionary<int, ReviewedAnalysisCopyReceipt>? reviewedCopies = null;
            var directories = new HashSet<string>(StringComparer.Ordinal);
            var fills = new List<FillDirectory>();
            var copyArtifacts = new List<CopyArtifactReceipt>();
            var anonymousCopies = new List<CopyAnonymousReceipt>();
            var copyDirectories = new List<CopyDirectoryReceipt>();
            var copyCleanups = new Dictionary<string, CopyCleanupPending>(StringComparer.Ordinal);
            bool copyArtifactsCut = false, anonymousCopiesCut = false, copyDirectoriesCut = false;
            bool copyCleanupsCut = false;
            bool copyReceiptSeen = false, copyReceiptsInvalid = false, journalDamaged = false;
            JournalRecord? continuationReservation = null;
            JournalRecord? continuationDisposition = null;
            bool continuationRecordsInvalid = false;
            bool fillsCut = false;
            var archiveTransactions = new ArchiveTransactionCollector();
            bool storageRecords = false;
            try
            {
                foreach (var record in JobJournal.ReadRecords(f.FullName, () =>
                {
                    journalDamaged = true;
                    archiveTransactions.DamagedRecord();
                }))
                {
                    if (record.Type.StartsWith("storage-", StringComparison.Ordinal) || record.Type == "begin" && record.Get("kind") == nameof(JobKind.StorageTransform))
                    { storageRecords = true; break; }
                    archiveTransactions.Read(record.Type, record.Node);
                    switch (record.Type)
                    {
                        case "begin" when begin is null:
                            begin = record;
                            if (record.Get("kind") == nameof(JobKind.ReviewedAnalysisCopy)) reviewedCopies = [];
                            break;
                        case "end": ended = true; break;
                        case "continuation-reservation":
                            if (continuationReservation is not null || continuationDisposition is not null) continuationRecordsInvalid = true;
                            continuationReservation = record;
                            break;
                        case "continuation-disposition":
                            if (continuationReservation is null || continuationDisposition is not null) continuationRecordsInvalid = true;
                            continuationDisposition = record;
                            break;
                        case "intent":
                            if (record.Step > 0)
                            {
                                var intent = new PendingIntent(record.Step, record.Get("op") ?? "", record.Get("path") ?? "",
                                    record.Get("target"), record.Get("staged")) { Via = record.Get("via") };
                                open[record.Step] = intent;
                                if (reviewedCopies is { Count: < ReviewedAnalysisCopyOperation.MaximumEntries } &&
                                    intent.Operation == JobJournal.ReviewedAnalysisCopyOp && intent.Target is { Length: > 0 } target)
                                    reviewedCopies.TryAdd(intent.Step, new(intent.Step, intent.Path, target, null));
                            }
                            break;
                        case "replacement-recovery":
                            if (record.Step > 0 && open.TryGetValue(record.Step, out var replacing))
                                open[record.Step] = replacing with { RecoveryPath = record.Get("path") };
                            break;
                        case "done":
                            if (record.Step <= 0) break;
                            string? resultName = record.Get("outcome");
                            if (!Enum.TryParse<StepOutcome>(resultName, out var outcome) || !Enum.IsDefined(outcome) || resultName != outcome.ToString())
                                break;
                            if (reviewedCopies?.TryGetValue(record.Step, out var receipt) == true)
                            {
                                if (receipt.Outcome is not null) break;
                                reviewedCopies[record.Step] = receipt with { Outcome = outcome };
                            }
                            // An uncertain or partial native transition still needs its recorded names on restart,
                            // even when an outcome record was durably appended before the process stopped.
                            if (outcome is StepOutcome.Uncertain or StepOutcome.PartiallyApplied) break;
                            open.Remove(record.Step);
                            completed++;
                            break;
                        case "stagedir":
                            if (record.Get("path") is { Length: > 0 } path) directories.Add(path);
                            break;
                        case "fill":
                            if (record.Get("src") is not { Length: > 0 } fs || record.Get("dst") is not { Length: > 0 } fd) break;
                            if (fills.Count < 10_000) fills.Add(new FillDirectory(fs, fd));
                            else fillsCut = true;
                            break;
                        case "copy-artifact":
                            copyReceiptSeen = true;
                            if (copyArtifacts.Count >= RecoverableTransferIntent.RootLimit)
                            {
                                copyArtifactsCut = true;
                                break;
                            }
                            if (record.Node["v"] is JsonValue version && version.TryGetValue<int>(out int value) && value is 1 or 2 or 3 &&
                                record.Get("src") is { } copySource && RecoverableTransferIntent.ValidPath(copySource) &&
                                record.Get("dst") is { } copyDestination && RecoverableTransferIntent.ValidPath(copyDestination) &&
                                record.Get("path") is { } copyArtifact && RecoverableTransferIntent.ValidPath(copyArtifact) &&
                                record.Get("identity") is { Length: > 0 and <= 128 } identity &&
                                (value == 1 || record.Get("birth") is { } birth && birth.Length == (value == 2 ? 24 : 16) &&
                                    birth.All(char.IsAsciiHexDigit) &&
                                    record.Node["length"] is JsonValue lengthValue &&
                                    lengthValue.TryGetValue<long>(out long length) && length >= 0))
                                copyArtifacts.Add(new(copySource, copyDestination, copyArtifact, identity,
                                    value != 1 ? record.Get("birth") : null,
                                    value != 1 ? record.Node["length"]!.GetValue<long>() : null));
                            else copyReceiptsInvalid = true;
                            break;
                        case "copy-anonymous":
                            copyReceiptSeen = true;
                            if (anonymousCopies.Count >= RecoverableTransferIntent.RootLimit)
                            {
                                anonymousCopiesCut = true;
                                break;
                            }
                            if (record.Node["v"] is JsonValue anonymousVersion && anonymousVersion.TryGetValue<int>(out int anonymousValue) && anonymousValue == 1 &&
                                record.Get("src") is { } anonymousSource && RecoverableTransferIntent.ValidPath(anonymousSource) &&
                                record.Get("dst") is { } anonymousDestination && RecoverableTransferIntent.ValidPath(anonymousDestination) &&
                                record.Get("identity") is { Length: > 0 and <= 128 } anonymousIdentity)
                                anonymousCopies.Add(new(anonymousSource, anonymousDestination, anonymousIdentity));
                            else copyReceiptsInvalid = true;
                            break;
                        case "copy-directory":
                            copyReceiptSeen = true;
                            if (copyDirectories.Count >= RecoverableTransferIntent.RootLimit)
                            {
                                copyDirectoriesCut = true;
                                break;
                            }
                            if (record.Node["v"] is JsonValue directoryVersion && directoryVersion.TryGetValue<int>(out int directoryValue) && directoryValue == 1 &&
                                record.Get("path") is { } copyDirectory && RecoverableTransferIntent.ValidPath(copyDirectory) &&
                                record.Get("identity") is { Length: > 0 and <= 128 } directoryIdentity)
                                copyDirectories.Add(new(copyDirectory, directoryIdentity));
                            else copyReceiptsInvalid = true;
                            break;
                        case "copy-cleanup-intent":
                            copyReceiptSeen = true;
                            if (record.Node["v"] is not JsonValue cleanupVersion ||
                                !cleanupVersion.TryGetValue<int>(out int cleanupValue) || cleanupValue is not (1 or 3) ||
                                record.Get("path") is not { } cleanupPath || !RecoverableTransferIntent.ValidPath(cleanupPath) ||
                                record.Get("quarantine") is not { } quarantine || !RecoverableTransferIntent.ValidPath(quarantine) ||
                                record.Get("identity") is not { Length: > 0 and <= 128 } cleanupIdentity ||
                                record.Get("birth") is not { } cleanupBirth ||
                                cleanupBirth.Length != (cleanupValue == 1 ? 24 : 16) ||
                                !cleanupBirth.All(char.IsAsciiHexDigit) ||
                                cleanupValue == 3 && quarantine != cleanupPath)
                            { copyReceiptsInvalid = true; break; }
                            if (copyCleanups.Count >= RecoverableTransferIntent.RootLimit)
                            { copyCleanupsCut = true; break; }
                            copyCleanups[cleanupPath] = new(cleanupPath, quarantine, cleanupIdentity, cleanupBirth);
                            break;
                        case "copy-cleanup-result":
                            copyReceiptSeen = true;
                            if (record.Node["v"] is not JsonValue resultVersion ||
                                !resultVersion.TryGetValue<int>(out int resultValue) || resultValue != 1 ||
                                record.Get("path") is not { } resultPath || !RecoverableTransferIntent.ValidPath(resultPath) ||
                                record.Get("quarantine") is not { } resultQuarantine || !RecoverableTransferIntent.ValidPath(resultQuarantine) ||
                                record.Get("outcome") is not "removed" and not "restored" and not "refused" ||
                                !copyCleanups.TryGetValue(resultPath, out var pendingCleanup) ||
                                pendingCleanup.Quarantine != resultQuarantine)
                            { copyReceiptsInvalid = true; break; }
                            copyCleanups.Remove(resultPath);
                            break;
                    }
                }
            }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            if (storageRecords) { result.Add(StoragePlaceholder(f.FullName)); continue; }
            if (begin is null && archiveTransactions.Snapshot.HasRecords) archiveTransactions.DamagedRecord();
            var archiveRecovery = archiveTransactions.Snapshot;
            var manifest = JobJournal.ManifestPathOf(f.FullName);
            if (ended && !archiveRecovery.RequiresReview && continuationReservation is null && !continuationRecordsInvalid && !journalDamaged)
            {
                continue;
            }
            if (begin is null)
            {
                if (!archiveRecovery.HasRecords)
                {
                    continue;
                }
                var unnamed = JobsMsg.ArchiveTransactionNeedsReviewText;
                begin = new JournalRecord(new JsonObject { ["kind"] = "ArchiveUpdate", ["title"] = unnamed.ToEnglish(), ["titleText"] = unnamed.ToStored() });
            }
            // Malformed scalar types must disable reconstruction without crashing the whole startup scan.
            var sources = begin.Node["sources"] is JsonArray arr && arr.Count <= JobJournal.HeaderSampleSize &&
                arr.All(x => x is JsonValue value && value.TryGetValue<string>(out _))
                ? arr.Select(x => x!.GetValue<string>()).ToList() : [];
            int sourceCount = begin.Node["sourceCount"] is JsonValue countValue && countValue.TryGetValue<int>(out int declared)
                ? declared : begin.Node.ContainsKey("sourceCount") ? -1 : sources.Count;
            DateTime.TryParse(begin.Get("created"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var created);
            var transferIntent = RecoverableTransferIntent.Read(begin.Node["transferIntent"], out var transferIntentProblem);
            string? continuationChild = continuationReservation?.Get("child");
            if (continuationReservation is not null &&
                (continuationReservation.Node["v"] is not JsonValue cv || !cv.TryGetValue<int>(out int continuationVersion) || continuationVersion != 1 ||
                 continuationReservation.Get("parent") != begin.Get("id") ||
                 !Guid.TryParseExact(continuationChild, "N", out var parsedChild) || parsedChild == Guid.Empty))
                continuationRecordsInvalid = true;
            bool childProved = continuationDisposition is not null && !continuationRecordsInvalid &&
                ContinuationChildProved(f.FullName, begin.Get("id"), continuationChild, continuationDisposition);
            if (continuationDisposition is not null && !childProved) continuationRecordsInvalid = true;
            if (ended && !archiveRecovery.RequiresReview && childProved) continue;
            bool continuationReserved = continuationReservation is not null || continuationRecordsInvalid;
            bool childLineageRecord = begin.Node.ContainsKey("continuationVersion") ||
                begin.Node.ContainsKey("continuationOf") || begin.Node.ContainsKey("continuationJournal");
            bool predecessorUncertain = childLineageRecord &&
                (begin.Node["continuationVersion"] is not JsonValue childVersion ||
                 !childVersion.TryGetValue<int>(out int childSchema) || childSchema != 1 ||
                 begin.Get("continuationOf") is not { } parentId ||
                 !ContinuationParentProved(f.FullName, begin.Get("id"), parentId, begin.Get("continuationJournal")));
            if (begin.Node["transferIntent"] is null && begin.Get("transferIntentProblem") is { Length: > 0 and <= 1024 } reason)
                transferIntentProblem = JobsMsg.IntentProblemSelectSourcesAgainText(LocalizedText.FromStored(begin.Get("transferIntentProblemText"), reason));
            if (continuationReserved)
                transferIntentProblem = JobsMsg.ContinuationChildReservedItsLineageUncertainText;
            if (predecessorUncertain)
                transferIntentProblem = JobsMsg.ContinuationPredecessorHasNoConfirmedHandoffText;
            // l10n: stored-form (a journal without a title: the word that stands for one)
            string title = begin.Get("title") ?? "Operation";
            var interrupted = new InterruptedJob(f.FullName, begin.Get("kind") ?? "?", title, created, sources,
                begin.Get("dest"), open.Values.OrderBy(i => i.Step).ToList(), directories.ToList(), completed, sourceCount)
            {
                TitleText = TitleOf(begin),
                JournalId = begin.Get("id"),
                ContinuationReserved = continuationReserved,
                ContinuationChildId = continuationRecordsInvalid ? null : continuationChild,
                ContinuationParentId = begin.Get("continuationOf"),
                JournalDamaged = journalDamaged || continuationRecordsInvalid || predecessorUncertain,
                FillDirectories = fills,
                CopyArtifacts = copyArtifacts,
                CopyArtifactsCut = copyArtifactsCut,
                AnonymousCopies = anonymousCopies,
                AnonymousCopiesCut = anonymousCopiesCut,
                CopyDirectories = copyDirectories,
                CopyDirectoriesCut = copyDirectoriesCut,
                CopyReceiptsInvalid = copyReceiptsInvalid || journalDamaged,
                CopyCleanupPending = copyCleanups.Values.ToArray(),
                CopyCleanupPendingCut = copyCleanupsCut,
                IsReviewedLocalCopy = begin.Node.ContainsKey("copyReviewVersion") || copyReceiptSeen,
                FillDirectoriesCut = fillsCut,
                ManifestPath = File.Exists(manifest) ? manifest : null,
                NewName = begin.Get("newName"),
                TransferIntent = transferIntent,
                TransferIntentProblem = transferIntentProblem,
                AdvisesNewTransfer = transferIntentProblem is not null && !continuationReserved && !predecessorUncertain,
                ArchiveTransactions = archiveRecovery,
                ReviewedCopyReceipts = reviewedCopies?.Values.OrderBy(receipt => receipt.Step).ToArray() ?? [],
            };
            if (transferIntent is not null && !transferIntent.Matches(interrupted))
            {
                bool lineage = continuationReserved || predecessorUncertain;
                interrupted = interrupted with
                {
                    TransferIntent = null,
                    TransferIntentProblem = lineage ? interrupted.TransferIntentProblem
                        : JobsMsg.OriginalSourceDestinationMappingInconsistentText,
                    AdvisesNewTransfer = !lineage,
                };
            }
            result.Add(interrupted);
        }
        return result;
    }

    /// <summary>
    /// Whether a running job holds the journal: its writer keeps it open from the first record to the last and shares
    /// only reading, which on Linux and macOS .NET backs with an advisory lock, so asking for it alone fails while it
    /// runs. A FileCat that crashed holds nothing. (On network home folders .NET takes no such lock; such a journal reads
    /// as interrupted, as before.)
    /// </summary>
    internal static bool InUse(string path)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return JobJournal.UnixJournalInUse(path);
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>Potential staged paths, bounded by <paramref name="limit"/>. Review their current bytes before deletion.</summary>
    public static IReadOnlyList<string> FindStagedLeftovers(InterruptedJob job, int limit = 1000, Action? check = null)
    {
        if (job.IsStorageTransform || job.IsReviewedAnalysisCopy || job.IsReviewedLocalCopy) return [];
        if (job.ArchiveTransactions.HasRecords || job.HasLegacyZipRecovery) return []; // Archive paths are evidence only.
        var id = Path.GetFileNameWithoutExtension(job.JournalPath);
        var shortId = id.Length >= 8 ? id[^8..] : id;
        var list = new List<string>();
        foreach (var dir in job.StagingDirectories)
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var prefix in new[] { StagedPrefix, LegacyStagedPrefix })
                    foreach (var path in Directory.EnumerateFiles(dir, prefix + shortId + "-*"))
                    {
                        check?.Invoke();
                        if (list.Count >= limit) return list;
                        if (!list.Contains(path, PathUtil.SafetyComparer)) list.Add(path);
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        foreach (var intent in job.OpenIntents)
        {
            check?.Invoke();
            if (list.Count >= limit) return list;
            if (intent.Staged is { } s && File.Exists(s) && !list.Contains(s)) list.Add(s);
        }
        return list;
    }

    public const long StagedReviewByteLimit = 64L * 1024 * 1024;
    public sealed record StagedFileReview(string Path, long Length, DateTime ModifiedUtc, DateTime CreatedUtc, string Sha256);

    /// <summary>
    /// Captures one finite, complete staged file through its registered provider. A name alone never authorizes
    /// deletion. Unknown, partial, linked, changing or over-budget content stays unreviewed and must be kept.
    /// This is a conservative byte/metadata check, not an atomic native file-identity guarantee.
    /// </summary>
    public static StagedFileReview? ReviewStagedFile(string path, ResourceProvider provider, Action? check = null, long byteLimit = StagedReviewByteLimit)
    {
        void Check() => check?.Invoke();
        try
        {
            Check(); var before = new FileInfo(path);
            if (!before.Exists || before.LinkTarget is not null || (before.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            long length = before.Length; var modified = before.LastWriteTimeUtc; var created = before.CreationTimeUtc;
            if (length < 0 || length > byteLimit) return null;
            Check(); using var source = ProgressiveContent.Sequential(provider.OpenContent(ItemRef.ForFileSystemPath(path, EntryKind.File)));
            Check(); if (source is null || source.Length != length || !Complete(source)) return null;
            var revision = source.GetRevision(); Check();
            if (revision is { } r && r.Length != length) return null;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var bytes = new byte[64 * 1024]; long offset = 0;
            while (true)
            {
                Check(); if (!Complete(source)) return null;
                int want = (int)Math.Min(bytes.Length, length - offset + 1);
                int n = source.Read(offset, bytes.AsSpan(0, want)); Check();
                if (!Complete(source) || n < 0 || n > want || n > length - offset) return null;
                if (n == 0) { if (offset != length) return null; break; }
                hash.AppendData(bytes, 0, n); offset += n;
            }
            Check(); var after = new FileInfo(path);
            if (!after.Exists || after.LinkTarget is not null || (after.Attributes & FileAttributes.ReparsePoint) != 0 ||
                after.Length != length || after.LastWriteTimeUtc != modified || after.CreationTimeUtc != created ||
                source.Length != length || source.GetRevision() != revision || !Complete(source)) return null;
            Check(); return new(path, length, modified, created, Convert.ToHexString(hash.GetHashAndReset()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }

        static bool Complete(IContentSource source) => source is not IPartialContent p || p.MissingRanges.Count == 0 && p.Caveat is null;
    }

    /// <summary>Rechecks the complete reviewed version immediately before deletion; returns false if it must be kept.</summary>
    public static bool DeleteReviewedStagedFile(StagedFileReview reviewed, ResourceProvider provider, Action? check = null)
    {
        if (ReviewStagedFile(reviewed.Path, provider, check) != reviewed) return false;
        check?.Invoke();
        try { File.Delete(reviewed.Path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Renames that were under way: the item still has its temporary name (<see cref="PendingIntent.Via"/>).</summary>
    public static IReadOnlyList<PendingIntent> FindRenameLeftovers(InterruptedJob job) =>
        job.IsStorageTransform || job.IsReviewedAnalysisCopy || job.IsReviewedLocalCopy || job.ArchiveTransactions.HasRecords ? [] :
            job.OpenIntents.Where(i => i.Operation == JobJournal.RenameViaOp && i.Via is { } via && (File.Exists(via) || Directory.Exists(via))).ToList();

    /// <summary>
    /// Immediately reviews and finishes finite temporary items, restoring the original name when the new one is
    /// taken. Callers with a confirmation dialog must retain ReviewRename's result across that dialog and use
    /// FinishReviewedRename. Unreviewable or unresolved items keep their temporary names and are reported.
    /// </summary>
    public static IReadOnlyList<LocalizedText> FinishRenames(IReadOnlyList<PendingIntent> leftovers, out int finished)
    {
        finished = 0;
        var report = new List<LocalizedText>();
        var files = new PortableFileOperations(); var provider = new LocalFileSystemProvider();
        foreach (var r in leftovers)
        {
            var reviewed = ReviewRename(r, files, provider);
            if (reviewed is null) { report.Add(JobsMsg.RenameItemNotReviewedKeptText(PathValue.Local(r.Via!))); continue; }
            var outcome = FinishReviewedRename(reviewed, files, provider); finished += outcome.Finished; report.AddRange(outcome.Report);
        }
        return report;
    }

    /// <summary>The paths of <see cref="ReviewCopies"/>'s incomplete copies: the files recovery may delete.</summary>
    public static IReadOnlyList<string> FindIncompleteCopies(InterruptedJob job, int limit = 1000) =>
        ReviewCopies(job, limit).Incomplete.Select(c => c.Path).ToList();

    /// <summary>
    /// Sorts the files the interrupted job's direct copies may have left (created after the job started, named like a
    /// file in a source folder the job copied from into that folder, and inside its known source selection). A copy cut short by the interruption is shorter
    /// than its source and holds exactly the source's first bytes (direct copies are never pre-sized, and the copy
    /// engine sets the time last): only such a file is <see cref="CopyReview.Incomplete"/>, and deleting it loses nothing
    /// the source does not hold. A file that differs in any other way (changed since, by the user or anything else, or
    /// copied from a source that changed since) is <see cref="CopyReview.Differing"/>: it is reported and never deleted.
    /// Bounded; reads at most the first megabyte of a file and its source; deletes nothing itself (release issue I19).
    /// </summary>
    public static CopyReview ReviewCopies(InterruptedJob job, int limit = 1000, Action? check = null)
    {
        if (job.IsStorageTransform || job.IsReviewedAnalysisCopy || job.IsReviewedLocalCopy) return new([], [], true);
        if (job.ArchiveTransactions.HasRecords) return new([], [], true);
        var incomplete = new List<IncompleteCopy>();
        var differing = new List<string>();
        bool limitReached = job.FillDirectoriesCut;
        if (job.FillDirectories.Count == 0) return new CopyReview(incomplete, differing, limitReached);
        // A fill record identifies a folder, not every file in it. Never admit an unrelated namesake merely
        // because it has a matching prefix. An unavailable or over-budget selection cannot authorize cleanup.
        check?.Invoke();
        if (job.SourceCount < 0 || job.SourceCount > limit || LoadSources(job) is not { } selection || selection.Count != job.SourceCount)
            return new CopyReview(incomplete, differing, true);
        var selectedPaths = new HashSet<string>(selection.Select(PathUtil.NormalizeForCompare), PathUtil.SafetyComparer);
        var selectedFolders = new List<string>();
        foreach (var path in selection)
        {
            check?.Invoke();
            try
            {
                var folder = new DirectoryInfo(path);
                if (folder.Exists && folder.LinkTarget is null && (folder.Attributes & FileAttributes.ReparsePoint) == 0)
                    selectedFolders.Add(PathUtil.NormalizeForCompare(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { return new CopyReview(incomplete, differing, true); }
        }
        var transfer = job.TransferIntent;
        if (transfer is not null && (!transfer.Matches(job) || !transfer.MatchesSources(selection)))
            return new CopyReview(incomplete, differing, true);

        IEnumerable<FileInfo> CandidateSources(FileInfo destination, IReadOnlyList<string> sourceFolders)
        {
            if (transfer is null)
            {
                foreach (var folder in sourceFolders) yield return new FileInfo(Path.Combine(folder, destination.Name));
                yield break;
            }
            foreach (var root in transfer.Roots)
            {
                string targetFolder = transfer.Flatten || string.IsNullOrEmpty(root.RelativeFolder)
                    ? transfer.Destination.Path : RelativeFolders.Resolve(transfer.Destination.Path, root.RelativeFolder);
                string target = Path.Combine(targetFolder, transfer.NewName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(root.Path)));
                string? candidate = null;
                if (selectedFolders.Contains(PathUtil.NormalizeForCompare(root.Path), PathUtil.SafetyComparer))
                {
                    if (PathUtil.IsSameOrUnder(destination.FullName, target) &&
                        (transfer.Filter is null || transfer.Filter.IsMatch(destination.Name)))
                        candidate = Path.Combine(root.Path, Path.GetRelativePath(target, destination.FullName));
                }
                else if (PathUtil.SafetyComparer.Equals(PathUtil.NormalizeForCompare(target), PathUtil.NormalizeForCompare(destination.FullName)))
                    candidate = root.Path;
                // The mapped file must also be covered by an actual durable direct-copy fill record.
                if (candidate is not null && Path.GetDirectoryName(candidate) is { } parent && sourceFolders.Contains(parent, PathUtil.SafetyComparer))
                    yield return new FileInfo(candidate);
            }
        }
        var since = job.CreatedUtc.AddSeconds(-2);
        int inspected = 0;
        foreach (var group in job.FillDirectories.GroupBy(f => f.Destination, PathUtil.SafetyComparer))
        {
            check?.Invoke();
            var sourceFolders = group.Select(f => f.Source).Distinct(PathUtil.SafetyComparer).ToList();
            IEnumerable<FileInfo> files;
            try
            {
                if (!Directory.Exists(group.Key)) continue;
                files = new DirectoryInfo(group.Key).EnumerateFiles();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            try
            {
                foreach (var dst in files)
                {
                    check?.Invoke();
                    if (inspected++ >= limit) return new CopyReview(incomplete, differing, true);
                    if (dst.CreationTimeUtc < since || dst.LinkTarget is not null || (dst.Attributes & FileAttributes.ReparsePoint) != 0 ||
                        dst.Name.StartsWith(StagedPrefix, StringComparison.Ordinal) || dst.Name.StartsWith(LegacyStagedPrefix, StringComparison.Ordinal)) continue;
                    var sources = CandidateSources(dst, sourceFolders)
                        .Where(s => (selectedPaths.Contains(PathUtil.NormalizeForCompare(s.FullName)) ||
                            selectedFolders.Any(folder => PathUtil.IsSameOrUnder(s.FullName, folder))) &&
                            s.Exists && s.LinkTarget is null).ToList();
                    if (sources.Count == 0) continue;
                    // Complete: the same size and time as a source it could have come from.
                    if (sources.Any(s => s.Length == dst.Length && Math.Abs((s.LastWriteTimeUtc - dst.LastWriteTimeUtc).TotalSeconds) <= 2)) continue;
                    var (content, source, contentHash) = Classify(dst, sources);
                    if (content == CopyContent.Complete) continue;
                    if (content == CopyContent.Differing)
                    {
                        if (differing.Count >= limit) { limitReached = true; continue; }
                        differing.Add(dst.FullName);
                    }
                    else
                    {
                        if (incomplete.Count >= limit) { limitReached = true; continue; }
                        incomplete.Add(new IncompleteCopy(dst.FullName, source!, dst.Length, dst.LastWriteTimeUtc, dst.CreationTimeUtc, contentHash));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return new CopyReview(incomplete, differing, limitReached);

        (CopyContent Content, string? Source, string? ContentHash) Classify(FileInfo dst, IReadOnlyList<FileInfo> sources)
        {
            // Direct copies are smaller than the limit, and so is anything cut short from one.
            if (dst.Length >= TransferExecutor.DirectCopyLimit) return (CopyContent.Differing, null, null);
            foreach (var s in sources)
            {
                check?.Invoke();
                if (s.Length < dst.Length || !StartsWithSameBytes(dst.FullName, dst.Length, s.FullName, out var contentHash, check)) continue;
                // The same bytes as its source with only the time not set yet is a complete copy.
                return s.Length == dst.Length ? (CopyContent.Complete, null, null) : (CopyContent.Incomplete, s.FullName, contentHash);
            }
            return (CopyContent.Differing, null, null);
        }
    }

    private enum CopyContent { Complete, Incomplete, Differing }

    /// <summary>
    /// Deletes the incomplete copies the user confirmed, each only after checking again that it is unchanged since the
    /// review (size, times and complete partial-file hash) and still holds exactly its source's first bytes; anything else is kept and named in
    /// <paramref name="kept"/>. Links are never deleted here. Returns how many files were deleted.
    /// </summary>
    public static int DeleteIncompleteCopies(IReadOnlyList<IncompleteCopy> copies, out IReadOnlyList<string> kept, Action? check = null)
    {
        int deleted = 0;
        var keptList = new List<string>();
        foreach (var c in copies)
        {
            check?.Invoke();
            try
            {
                var now = new FileInfo(c.Path);
                var source = new FileInfo(c.Source);
                if (c.ContentSHA256 is null || !now.Exists || now.LinkTarget is not null || (now.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    now.Length != c.Length || now.LastWriteTimeUtc != c.ModifiedUtc || now.CreationTimeUtc != c.CreatedUtc ||
                    !source.Exists || source.LinkTarget is not null || source.Length <= c.Length ||
                    !StartsWithSameBytes(c.Path, c.Length, source.FullName, out var contentHash, check) || contentHash != c.ContentSHA256)
                {
                    if (now.Exists) keptList.Add(c.Path);
                    continue;
                }
                check?.Invoke(); File.Delete(c.Path);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                keptList.Add(c.Path);
            }
        }
        kept = keptList;
        return deleted;
    }

    /// <summary>
    /// True when <paramref name="path"/> is <paramref name="length"/> bytes long and those bytes are exactly the first
    /// bytes of <paramref name="source"/>. Files are opened for reading only, never locking out other programs.
    /// </summary>
    private static bool StartsWithSameBytes(string path, long length, string source, out string? contentHash, Action? check = null)
    {
        contentHash = null;
        if (length > TransferExecutor.DirectCopyLimit) return false;
        try
        {
            using var a = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            using var b = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
            if (a.Length != length || b.Length < length) return false;
            var x = new byte[64 * 1024];
            var y = new byte[64 * 1024];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long left = length;
            while (left > 0)
            {
                check?.Invoke();
                int want = (int)Math.Min(x.Length, left);
                a.ReadExactly(x, 0, want);
                b.ReadExactly(y, 0, want);
                check?.Invoke();
                if (!x.AsSpan(0, want).SequenceEqual(y.AsSpan(0, want))) return false;
                hash.AppendData(x, 0, want);
                left -= want;
            }
            check?.Invoke(); contentHash = Convert.ToHexString(hash.GetHashAndReset()); return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Every source path of the job (header or manifest), or null when they are not all known.</summary>
    public static IReadOnlyList<string>? LoadSources(InterruptedJob job)
    {
        if (job.IsStorageTransform) return null;
        if (job.SourceCount < 0 || job.SourceCount > JobJournal.ManifestLimit) return null;
        if (job.SourceCount == job.Sources.Count) return job.Sources;
        if (job.ManifestPath is not { } manifest) return null;
        try
        {
            var list = new List<string>(Math.Min(job.SourceCount, JobJournal.ManifestLimit));
            foreach (var line in JobJournal.ReadBoundedLines(manifest))
            {
                if (line.Length > 0) list.Add(line);
                if (list.Count > JobJournal.ManifestLimit) return null;
            }
            // A manifest cut short (a crash while it was written) is not the job's selection.
            return list.Count == job.SourceCount ? list : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Marks the journal as reconciled so it no longer appears as interrupted.</summary>
    public static void Close(InterruptedJob job, LocalizedText resolution) => TryClose(job, resolution);

    /// <summary>Reconciles an exclusively claimed, unchanged journal. Source manifests remain as evidence.</summary>
    public static bool TryClose(InterruptedJob job, LocalizedText resolution)
    {
        try
        {
            using var claim = TryClaimCleanup(job);
            return claim?.TryClose(resolution) == true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException) { return false; }
    }

    /// <summary>Rejects a journal that ended, disappeared or is held by a live writer.</summary>
    public static bool IsInterrupted(InterruptedJob job)
    {
        if (InUse(job.JournalPath)) return false;
        if (job.IsStorageTransform || HasStorageRecords(job.JournalPath))
        {
            try { return ReadStorageHistory(job.JournalPath).ReviewPending; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
        }
        try
        {
            bool began = false;
            bool ended = false;
            var archives = new ArchiveTransactionCollector();
            foreach (var record in JobJournal.ReadRecords(job.JournalPath, archives.DamagedRecord))
            {
                archives.Read(record.Type, record.Node);
                if (record.Type == "end") ended = true;
                if (record.Type == "begin") began = true;
            }
            if (!began && archives.Snapshot.HasRecords) archives.DamagedRecord();
            return archives.Snapshot.RequiresReview || began && !ended;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Read bounded archive recovery evidence afresh. This does not inspect artifacts or grant mutation authority.</summary>
    public static ArchiveTransactionRecovery ReadArchiveTransactions(string path)
    {
        var archives = new ArchiveTransactionCollector();
        bool began = false;
        foreach (var record in JobJournal.ReadRecords(path, archives.DamagedRecord))
        {
            if (record.Type == "begin") began = true;
            archives.Read(record.Type, record.Node);
        }
        if (!began && archives.Snapshot.HasRecords) archives.DamagedRecord();
        return archives.Snapshot;
    }

    /// <summary>The title of a journal's job for people, also when the journal has none.</summary>
    public static LocalizedText TitleOf(JournalRecord? begin) => begin?.Get("title") is { } title
        ? LocalizedText.FromStored(begin.Get("titleText"), title) : JobsMsg.UntitledOperationText;

    /// <summary>The last record of a journal. Its summary is in English and in the form that another language reads.</summary>
    /// <param name="named">The state whose name the summary is, when there was nothing else to say.</param>
    internal static JsonObject EndRecord([Technical] string state, LocalizedText summary, JobState? named = null)
    {
        var end = EndRecord(state, summary.ToEnglish());
        end["summaryText"] = summary.ToStored();
        if (named is { } said) end["summaryState"] = said.ToString();
        return end;
    }

    internal static JsonObject EndRecord([Technical] string state, [Technical] string summary) =>
        new() { ["t"] = "end", ["state"] = state, ["summary"] = summary, ["time"] = DateTime.UtcNow.ToString("O") };

    private static string Line(JsonObject o)
    {
        var json = o.ToJsonString();
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        if (bytes.Length > JobJournal.MaxJournalLineBytes - 10)
            throw Fault.New<IOException>(JobsMsg.JobJournalRecordTooLargeToText);
        return $"{Crc32.HashToUInt32(bytes):x8} {json}\n";
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
