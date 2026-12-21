using System.Text;
using System.Text.Json.Nodes;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.State;

namespace FileCat.Core.Jobs;

public static partial class JournalRecovery
{
    internal static bool IsLocalExt4(string path, Microsoft.Win32.SafeHandles.SafeFileHandle handle) =>
        IsExt4(handle) && UnixFiles.LinuxMountId(path) is { } mount && UnixFiles.LinuxMountId(handle) == mount;

    private static bool ContinuationChildProved(string predecessorPath, string? parentId, string? childId,
        JournalRecord disposition)
    {
        try
        {
            if (disposition.Node["v"] is not JsonValue version || !version.TryGetValue<int>(out int value) || value != 1 ||
                disposition.Get("parent") != parentId || disposition.Get("child") != childId ||
                disposition.Get("childJournal") is not { Length: > 0 and < 256 } fileName ||
                Path.GetFileName(fileName) != fileName || !fileName.StartsWith("job-", StringComparison.Ordinal) ||
                !fileName.EndsWith(".fcj", StringComparison.Ordinal)) return false;
            string path = Path.Combine(Path.GetDirectoryName(predecessorPath)!, fileName);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
            var begin = JobJournal.ReadRecords(path).FirstOrDefault();
            return begin is { Type: "begin" } && begin.Get("id") == childId &&
                begin.Get("continuationOf") == parentId &&
                begin.Get("continuationJournal") == Path.GetFileName(predecessorPath) &&
                begin.Node["continuationVersion"] is JsonValue childVersion &&
                childVersion.TryGetValue<int>(out int childValue) && childValue == 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { return false; }
    }

    private static bool ContinuationParentProved(string childPath, string? childId, string parentId,
        string? parentFileName)
    {
        try
        {
            if (!Guid.TryParseExact(parentId, "N", out var parent) || parent == Guid.Empty ||
                parentFileName is not { Length: > 0 and < 256 } || Path.GetFileName(parentFileName) != parentFileName ||
                !parentFileName.StartsWith("job-", StringComparison.Ordinal) ||
                !parentFileName.EndsWith(".fcj", StringComparison.Ordinal)) return false;
            string path = Path.Combine(Path.GetDirectoryName(childPath)!, parentFileName);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
            bool damaged = false;
            var records = JobJournal.ReadRecords(path, () => damaged = true).ToArray();
            if (damaged || records.Count(r => r.Type == "begin") != 1 || records.Count(r => r.Type == "end") != 1 ||
                records.Count(r => r.Type == "continuation-reservation") != 1 ||
                records.Count(r => r.Type == "continuation-disposition") != 1 || records[^1].Type != "end") return false;
            var begin = records.First(r => r.Type == "begin");
            var reservation = records.First(r => r.Type == "continuation-reservation");
            var disposition = records.First(r => r.Type == "continuation-disposition");
            return begin.Get("id") == parentId &&
                reservation.Node["v"] is JsonValue reservationVersion &&
                reservationVersion.TryGetValue<int>(out int reservationValue) && reservationValue == 1 &&
                disposition.Node["v"] is JsonValue dispositionVersion &&
                dispositionVersion.TryGetValue<int>(out int dispositionValue) && dispositionValue == 1 &&
                reservation.Get("parent") == parentId &&
                reservation.Get("child") == childId && disposition.Get("parent") == parentId &&
                disposition.Get("child") == childId && disposition.Get("childJournal") == Path.GetFileName(childPath) &&
                Array.IndexOf(records, reservation) < Array.IndexOf(records, disposition) &&
                Array.IndexOf(records, disposition) < records.Length - 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { return false; }
    }

    /// <summary>
    /// Claim one interrupted ordinary journal by its descriptor, durable begin identity and local volume.
    /// This is shared by ordinary closure and the first step of a continuation handoff.
    /// </summary>
    private static FileStream? TryClaimOrdinary(InterruptedJob job, out IReadOnlyList<JournalRecord> records,
        LinuxHeldJournalDirectory? heldDirectory = null)
    {
        records = [];
        if (job.IsStorageTransform || job.IsReviewedLocalCopy || job.JournalId is null) return null;
        FileStream? held = null;
        bool accepted = false;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string? root = Path.GetPathRoot(job.JournalPath);
                if (PathUtil.IsUncPath(job.JournalPath) || root is null || new DriveInfo(root).DriveType != DriveType.Fixed ||
                    (File.GetAttributes(job.JournalPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    return null;
            }
            if (OperatingSystem.IsMacOS() && !SystemPrompts.IsLocalMacVolume(job.JournalPath)) return null;
            if (heldDirectory is not null)
            {
                if (!string.Equals(Path.GetDirectoryName(job.JournalPath), heldDirectory.VisiblePath,
                    StringComparison.Ordinal)) return null;
                held = heldDirectory.OpenExisting(Path.GetFileName(job.JournalPath), out _);
            }
            else held = new FileStream(job.JournalPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (!VerifyOrdinaryClaim(job.JournalPath, held, guardedBtrfs: heldDirectory is not null)) return null;
            records = JobJournal.ReadHeldRecords(held, out bool damaged);
            if (damaged || records.Count(record => record.Type == "begin") != 1 ||
                records.Any(record => record.Type == "end" || record.Type.StartsWith("storage-", StringComparison.Ordinal)))
                return null;
            var begin = records.First(record => record.Type == "begin");
            if (begin.Get("id") != job.JournalId || begin.Get("kind") != job.Kind || begin.Get("title") != job.Title)
                return null;
            var archives = new ArchiveTransactionCollector();
            foreach (var record in records) archives.Read(record.Type, record.Node);
            if (archives.Snapshot.RequiresReview) return null;
            if (heldDirectory is not null)
                heldDirectory.VerifyFile(Path.GetFileName(job.JournalPath), held.SafeFileHandle,
                    UnixFiles.Stat(held.SafeFileHandle)!.Value.Identity.ToString());
            accepted = true;
            return held;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
        { return null; }
        finally { if (!accepted) held?.Dispose(); }
    }

    private static bool VerifyOrdinaryClaim(string path, FileStream held, bool guardedBtrfs = false)
    {
        if (held.Length is <= 0 or > 64L * 1024 * 1024) return false;
        if (OperatingSystem.IsWindows())
        {
            string? root = Path.GetPathRoot(path);
            return !PathUtil.IsUncPath(path) && root is not null && new DriveInfo(root).DriveType == DriveType.Fixed &&
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        }
        if (OperatingSystem.IsMacOS() && !SystemPrompts.IsLocalMacVolume(path)) return false;
        if (FlockCleanup(checked((int)held.SafeFileHandle.DangerousGetHandle()), 2 | 4) != 0 ||
            UnixFiles.Stat(path) is not { IsRegular: true, LinkCount: 1 } named ||
            UnixFiles.Stat(held.SafeFileHandle)?.Identity != named.Identity ||
            OperatingSystem.IsLinux() && !(guardedBtrfs
                ? LinuxGuardedStateVolume.Matches(path, held.SafeFileHandle)
                : IsLocalExt4(path, held.SafeFileHandle)))
            return false;
        return true;
    }

    /// <summary>
    /// Claim a predecessor and its source manifest before reviewed cleanup. The caller reserves only
    /// when it is ready to admit the assigned child; stopping before that point releases the claim.
    /// </summary>
    internal static ContinuationClaim? TryClaimContinuation(InterruptedJob job, Guid child,
        IReadOnlyList<string>? expectedSources = null, LinuxHeldJournalDirectory? heldDirectory = null) =>
        TryClaimContinuationCore(job, child, expectedSources, reserve: false, heldDirectory: heldDirectory);

    /// <summary>A direct reservation fixture for the crash boundary after intent is durably assigned.</summary>
    internal static ContinuationClaim? TryReserveContinuation(InterruptedJob job, Guid child,
        IReadOnlyList<string>? expectedSources = null, LinuxHeldJournalDirectory? heldDirectory = null) =>
        TryClaimContinuationCore(job, child, expectedSources, reserve: true, heldDirectory: heldDirectory);

    private static ContinuationClaim? TryClaimContinuationCore(InterruptedJob job, Guid child,
        IReadOnlyList<string>? expectedSources, bool reserve, LinuxHeldJournalDirectory? heldDirectory)
    {
        if (job.Kind is not (nameof(JobKind.Copy) or nameof(JobKind.Move))) return null;
        if (child == Guid.Empty || !Guid.TryParseExact(job.JournalId, "N", out var parent) || parent == Guid.Empty ||
            job.SourceCount is <= 0 or > RecoverableTransferIntent.RootLimit) return null;
        FileStream? held = TryClaimOrdinary(job, out var records, heldDirectory);
        if (held is null) return null;
        FileStream? manifestHeld = null;
        try
        {
            if (records.Any(record => record.Type.StartsWith("continuation-", StringComparison.Ordinal))) return null;
            IReadOnlyList<string> durableSources = job.Sources;
            string? manifestPath = null;
            if (job.SourceCount > JobJournal.HeaderSampleSize)
            {
                manifestPath = JobJournal.ManifestPathOf(job.JournalPath);
                if (job.ManifestPath is null ||
                    !string.Equals(Path.GetFullPath(job.ManifestPath), Path.GetFullPath(manifestPath),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return null;
                manifestHeld = heldDirectory is null
                    ? new FileStream(manifestPath, FileMode.Open, FileAccess.Read, FileShare.None)
                    : heldDirectory.OpenExisting(Path.GetFileName(manifestPath), out _);
                if (manifestHeld.Length is <= 0 or > 16L * 1024 * 1024 ||
                    !VerifyOrdinaryClaim(manifestPath, manifestHeld, guardedBtrfs: heldDirectory is not null)) return null;
                durableSources = JobJournal.ReadHeldManifest(manifestHeld);
            }
            if (durableSources.Count != job.SourceCount || durableSources.Any(path => !RecoverableTransferIntent.ValidPath(path)) ||
                !durableSources.Take(job.Sources.Count).SequenceEqual(job.Sources, StringComparer.Ordinal) ||
                expectedSources is not null && !durableSources.SequenceEqual(expectedSources, StringComparer.Ordinal)) return null;
            if (!VerifyOrdinaryClaim(job.JournalPath, held, guardedBtrfs: heldDirectory is not null) ||
                manifestHeld is not null && !VerifyOrdinaryClaim(manifestPath!, manifestHeld,
                    guardedBtrfs: heldDirectory is not null)) return null;
            string? heldIdentity = heldDirectory is null ? null : UnixFiles.Stat(held.SafeFileHandle)?.Identity.ToString();
            string? manifestIdentity = heldDirectory is null || manifestHeld is null ? null :
                UnixFiles.Stat(manifestHeld.SafeFileHandle)?.Identity.ToString();
            if (heldDirectory is not null)
            {
                heldDirectory.VerifyFile(Path.GetFileName(job.JournalPath), held.SafeFileHandle, heldIdentity!);
                if (manifestHeld is not null)
                    heldDirectory.VerifyFile(Path.GetFileName(manifestPath!), manifestHeld.SafeFileHandle,
                        manifestIdentity!);
            }
            var claim = new ContinuationClaim(job.JournalPath, job.JournalId!, child, held, manifestPath,
                manifestHeld, heldDirectory, heldIdentity, manifestIdentity);
            if (reserve) claim.Reserve();
            held = null;
            manifestHeld = null;
            return claim;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { return null; }
        finally { manifestHeld?.Dispose(); held?.Dispose(); }
    }

    internal static ContinuationClaim? TryReserveContinuation(InterruptedJob job) =>
        TryReserveContinuation(job, Guid.NewGuid());

    /// <summary>Exclusive, owner-bound predecessor claim after its durable continuation reservation.</summary>
    public sealed class ContinuationClaim : IDisposable
    {
        private readonly FileStream _held;
        private readonly FileStream? _manifestHeld;
        private readonly string? _manifestPath;
        private readonly LinuxHeldJournalDirectory? _heldDirectory;
        private readonly string? _heldIdentity, _manifestIdentity;
        private bool _reserved;
        private bool _disposed;

        internal ContinuationClaim(string path, string parentId, Guid childId, FileStream held,
            string? manifestPath, FileStream? manifestHeld, LinuxHeldJournalDirectory? heldDirectory,
            string? heldIdentity, string? manifestIdentity)
        { JournalPath = path; ParentId = parentId; ChildId = childId; _held = held;
          _manifestPath = manifestPath; _manifestHeld = manifestHeld; _heldDirectory = heldDirectory;
          _heldIdentity = heldIdentity; _manifestIdentity = manifestIdentity; }

        public string JournalPath { get; }
        public string ParentId { get; }
        public Guid ChildId { get; }

        public void Verify()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!VerifyOrdinaryClaim(JournalPath, _held, guardedBtrfs: _heldDirectory is not null) ||
                _manifestHeld is not null && !VerifyOrdinaryClaim(_manifestPath!, _manifestHeld,
                    guardedBtrfs: _heldDirectory is not null))
                throw new IOException("The continuation lost its exclusive local journal claim.");
            _heldDirectory?.VerifyFile(Path.GetFileName(JournalPath), _held.SafeFileHandle, _heldIdentity!);
            if (_manifestHeld is not null)
                _heldDirectory?.VerifyFile(Path.GetFileName(_manifestPath!), _manifestHeld.SafeFileHandle,
                    _manifestIdentity!);
        }

        /// <summary>Assign the child durably before creating its journal or admitting a worker.</summary>
        internal void Reserve()
        {
            Verify();
            if (_reserved) throw new InvalidOperationException("The continuation child is already reserved.");
            string line = Line(new JsonObject
            {
                ["t"] = "continuation-reservation", ["v"] = 1,
                ["parent"] = ParentId, ["child"] = ChildId.ToString("N"),
                ["pid"] = Environment.ProcessId, ["time"] = DateTime.UtcNow.ToString("O"),
            });
            _held.Position = _held.Length;
            _held.Write(Encoding.UTF8.GetBytes(line));
            _held.Flush(flushToDisk: true);
            Verify();
            _reserved = true;
        }

        internal void Complete(JobJournal child)
        {
            if (!_reserved) throw new InvalidOperationException("The continuation child has no durable reservation.");
            Verify();
            if (!child.VerifyPathIdentity() ||
                !string.Equals(Path.GetDirectoryName(child.Path), Path.GetDirectoryName(JournalPath),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException("The continuation child journal lost its local identity.");
            bool damaged = false;
            IReadOnlyList<JournalRecord> records;
            if (_heldDirectory is null)
                records = JobJournal.ReadRecords(child.Path, () => damaged = true).ToArray();
            else
            {
                using var childHeld = _heldDirectory.OpenExisting(Path.GetFileName(child.Path), out _);
                records = JobJournal.ReadHeldRecords(childHeld, out damaged);
            }
            if (damaged || records.Count(record => record.Type == "begin") != 1 ||
                records.Any(record => record.Type == "end") ||
                records.First(record => record.Type == "begin") is not { } begin ||
                begin.Get("id") != ChildId.ToString("N") || begin.Get("continuationOf") != ParentId ||
                begin.Node["continuationVersion"] is not JsonValue version ||
                !version.TryGetValue<int>(out int value) || value != 1)
                throw new InvalidDataException("The child journal does not prove its predecessor and assigned identity.");
            var disposition = Line(new JsonObject
            {
                ["t"] = "continuation-disposition", ["v"] = 1,
                ["parent"] = ParentId, ["child"] = ChildId.ToString("N"),
                ["childJournal"] = Path.GetFileName(child.Path),
                ["time"] = DateTime.UtcNow.ToString("O"),
            });
            var end = Line(new JsonObject
            {
                ["t"] = "end", ["state"] = "Interrupted",
                ["summary"] = "Continued by assigned child " + ChildId.ToString("N"),
                ["time"] = DateTime.UtcNow.ToString("O"),
            });
            Verify();
            _held.Position = _held.Length;
            _held.Write(Encoding.UTF8.GetBytes(disposition + end));
            _held.Flush(flushToDisk: true);
            Verify();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _manifestHeld?.Dispose(); }
            finally { _held.Dispose(); }
        }
    }
}
