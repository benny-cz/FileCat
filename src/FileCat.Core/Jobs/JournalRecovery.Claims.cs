using System.Text;
using System.Text.Json.Nodes;
using FileCat.Core.FileSystem;

namespace FileCat.Core.Jobs;

public static partial class JournalRecovery
{
    /// <summary>Claim a reviewed local copy journal before offering its artifact cleanup prompt.</summary>
    internal static ReviewedCopyCleanupClaim? TryClaimReviewedCopyCleanup(InterruptedJob job,
        LinuxHeldJournalDirectory? heldDirectory = null, IWindowsCopyArtifactRetirement? windowsRetirement = null)
    {
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) ||
            OperatingSystem.IsWindows() && (windowsRetirement is null || heldDirectory is not null) ||
            job.Kind != nameof(JobKind.Copy) || !job.IsReviewedLocalCopy ||
            job.JournalId is null || job.CopyArtifactsCut || job.CopyCleanupPendingCut || job.CopyReceiptsInvalid)
            return null;
        FileStream? held = null;
        FileStream? manifestHeld = null;
        string? manifestPath = null;
        string? manifestIdentity = null;
        IReadOnlyList<string>? verifiedSources = null;
        bool accepted = false;
        try
        {
            if (OperatingSystem.IsWindows()) PathUtil.RequireOrdinaryWindowsPath(job.JournalPath, allowMissing: false);
            string? heldIdentity = null;
            string leaf = Path.GetFileName(job.JournalPath);
            if (heldDirectory is not null)
            {
                if (!string.Equals(Path.GetDirectoryName(job.JournalPath), heldDirectory.VisiblePath,
                    StringComparison.Ordinal)) return null;
                held = heldDirectory.OpenExisting(leaf, out heldIdentity);
                heldDirectory.VerifyFile(leaf, held.SafeFileHandle, heldIdentity);
            }
            else held = new FileStream(job.JournalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (!VerifyOrdinaryClaim(job.JournalPath, held, guardedBtrfs: heldDirectory is not null)) return null;
            var records = JobJournal.ReadHeldRecords(held, out bool damaged);
            if (damaged || records.Count(record => record.Type == "begin") != 1 ||
                records.Any(record => record.Type == "end" || record.Type.StartsWith("continuation-", StringComparison.Ordinal) ||
                    record.Type.StartsWith("storage-", StringComparison.Ordinal))) return null;
            var begin = records.First(record => record.Type == "begin");
            if (begin.Get("id") != job.JournalId || begin.Get("kind") != job.Kind || begin.Get("title") != job.Title)
                return null;
            if (!ReviewedCopyBeginMatchesJob(begin, job) ||
                job.SourceCount is <= 0 or > JobJournal.ManifestLimit) return null;
            verifiedSources = job.Sources;
            if (job.SourceCount > JobJournal.HeaderSampleSize)
            {
                manifestPath = JobJournal.ManifestPathOf(job.JournalPath);
                if (job.ManifestPath is null ||
                    !PathUtil.SafetyComparer.Equals(Path.GetFullPath(job.ManifestPath),
                        Path.GetFullPath(manifestPath))) return null;
                if (OperatingSystem.IsWindows())
                    PathUtil.RequireOrdinaryWindowsPath(manifestPath, allowMissing: false);
                manifestHeld = heldDirectory is null
                    ? new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.None)
                    : heldDirectory.OpenExisting(Path.GetFileName(manifestPath), out manifestIdentity);
                if (manifestHeld.Length is <= 0 or > 16L * 1024 * 1024 ||
                    !VerifyOrdinaryClaim(manifestPath, manifestHeld, guardedBtrfs: heldDirectory is not null)) return null;
                if (heldDirectory is not null)
                    heldDirectory.VerifyFile(Path.GetFileName(manifestPath), manifestHeld.SafeFileHandle,
                        manifestIdentity!);
                verifiedSources = JobJournal.ReadHeldManifest(manifestHeld);
            }
            if (verifiedSources.Count != job.SourceCount ||
                verifiedSources.Any(path => !RecoverableTransferIntent.ValidPath(path)) ||
                !verifiedSources.Take(job.Sources.Count)
                    .SequenceEqual(job.Sources, StringComparer.Ordinal) ||
                manifestHeld is not null && !VerifyOrdinaryClaim(manifestPath!, manifestHeld,
                    guardedBtrfs: heldDirectory is not null)) return null;
            if (heldDirectory is not null) heldDirectory.VerifyFile(leaf, held.SafeFileHandle, heldIdentity!);
            if (heldDirectory is not null && manifestHeld is not null)
                heldDirectory.VerifyFile(Path.GetFileName(manifestPath!), manifestHeld.SafeFileHandle,
                    manifestIdentity!);
            accepted = true;
            return new ReviewedCopyCleanupClaim(job, held, heldDirectory, heldIdentity, windowsRetirement,
                manifestHeld, manifestPath, manifestIdentity, verifiedSources);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        { return null; }
        finally { if (!accepted) { manifestHeld?.Dispose(); held?.Dispose(); } }
    }

    internal sealed class ReviewedCopyCleanupClaim : IDisposable
    {
        private readonly InterruptedJob _job;
        private readonly FileStream _held;
        private readonly LinuxHeldJournalDirectory? _heldDirectory;
        private readonly string? _heldIdentity;
        private readonly IWindowsCopyArtifactRetirement? _windowsRetirement;
        private readonly FileStream? _manifestHeld;
        private readonly string? _manifestPath;
        private readonly string? _manifestIdentity;
        private readonly IReadOnlyList<string>? _verifiedSources;
        private readonly object _gate = new();
        private bool _disposed;

        internal ReviewedCopyCleanupClaim(InterruptedJob job, FileStream held,
            LinuxHeldJournalDirectory? heldDirectory, string? heldIdentity,
            IWindowsCopyArtifactRetirement? windowsRetirement, FileStream? manifestHeld,
            string? manifestPath, string? manifestIdentity, IReadOnlyList<string>? verifiedSources)
        { _job = job; _held = held; _heldDirectory = heldDirectory; _heldIdentity = heldIdentity;
            _windowsRetirement = windowsRetirement; _manifestHeld = manifestHeld;
            _manifestPath = manifestPath; _manifestIdentity = manifestIdentity;
            _verifiedSources = verifiedSources; }

        public void Verify()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (OperatingSystem.IsWindows())
                    PathUtil.RequireOrdinaryWindowsPath(_job.JournalPath, allowMissing: false);
                if (!VerifyOrdinaryClaim(_job.JournalPath, _held, guardedBtrfs: _heldDirectory is not null))
                    throw new IOException("The reviewed copy journal lost its exclusive local claim.");
                if (_manifestHeld is not null)
                {
                    if (OperatingSystem.IsWindows())
                        PathUtil.RequireOrdinaryWindowsPath(_manifestPath!, allowMissing: false);
                    if (!VerifyOrdinaryClaim(_manifestPath!, _manifestHeld,
                        guardedBtrfs: _heldDirectory is not null))
                        throw new IOException("The reviewed copy source manifest lost its exclusive local claim.");
                    _heldDirectory?.VerifyFile(Path.GetFileName(_manifestPath!), _manifestHeld.SafeFileHandle,
                        _manifestIdentity!);
                }
                _heldDirectory?.VerifyFile(Path.GetFileName(_job.JournalPath), _held.SafeFileHandle,
                    _heldIdentity!);
            }
        }

        public DirectCopyCleanupReview? Review(CopyArtifactReceipt receipt)
        {
            lock (_gate)
            {
                Verify();
                var review = ReviewDirectCopyCleanup(_job, receipt, _verifiedSources,
                    guardedBtrfs: _heldDirectory is not null);
                Verify();
                return review;
            }
        }

        public PendingDirectCopyCleanupReview? ReviewPending(CopyArtifactReceipt receipt)
        {
            lock (_gate)
            {
                Verify();
                var review = ReviewPendingDirectCopyCleanup(_job, receipt, _verifiedSources,
                    guardedBtrfs: _heldDirectory is not null);
                Verify();
                return review;
            }
        }

        public DirectCopyCleanupResult Delete(DirectCopyCleanupReview review)
        {
            lock (_gate)
            {
                Verify();
                var result = DeleteReviewedDirectCopyCore(_job, review, _held,
                    windowsRetirement: _windowsRetirement, verifiedSources: _verifiedSources,
                    guardedBtrfs: _heldDirectory is not null);
                Verify();
                return result;
            }
        }

        public DirectCopyCleanupResult Finish(PendingDirectCopyCleanupReview review)
        {
            lock (_gate)
            {
                Verify();
                var result = FinishPendingDirectCopyCleanupCore(_job, review, _held,
                    _windowsRetirement, _verifiedSources, guardedBtrfs: _heldDirectory is not null);
                Verify();
                return result;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                try { _manifestHeld?.Dispose(); }
                finally { _held.Dispose(); }
            }
        }
    }

    /// <summary>Claim a local ordinary journal before reviewing any cleanup that can change user files.</summary>
    internal static OrdinaryRecoveryClaim? TryClaimCleanup(InterruptedJob job)
    {
        var held = TryClaimOrdinary(job, out var records);
        if (held is null) return null;
        if (records.Any(record => record.Type.StartsWith("continuation-", StringComparison.Ordinal)))
        { held.Dispose(); return null; }
        return new OrdinaryRecoveryClaim(job.JournalPath, held);
    }

    internal sealed class OrdinaryRecoveryClaim : IDisposable
    {
        private readonly FileStream _held;
        private readonly object _gate = new();
        private bool _disposed, _closed;

        internal OrdinaryRecoveryClaim(string path, FileStream held) { JournalPath = path; _held = held; }
        public string JournalPath { get; }

        public void Verify()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_closed || !VerifyOrdinaryClaim(JournalPath, _held))
                    throw new IOException("The ordinary recovery journal lost its exclusive local claim.");
            }
        }

        public bool TryClose(string resolution)
        {
            if (string.IsNullOrWhiteSpace(resolution)) return false;
            lock (_gate)
            {
                Verify();
                string closure = Line(new JsonObject { ["t"] = "end", ["state"] = "Interrupted",
                    ["summary"] = resolution, ["time"] = DateTime.UtcNow.ToString("O") });
                _held.Position = _held.Length;
                _held.Write(Encoding.UTF8.GetBytes(closure));
                _held.Flush(flushToDisk: true);
                _closed = true;
                return true;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _held.Dispose();
            }
        }
    }
}
