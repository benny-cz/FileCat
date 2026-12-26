using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Archives.Unix;

/// <summary>
/// Retains one unfinished archive journal through a pinned parent descriptor and an exclusive advisory lock for the whole
/// review and append. The held file, not its pathname, is re-observed before every recovery record.
/// </summary>
internal sealed partial class UnixArchiveRecoveryJournal : IDisposable
{
    private readonly SafeFileHandle parent;
    private readonly SafeFileHandle file;
    private readonly string parentPath, leaf;
    private readonly FileIdentity parentIdentity, identity;
    internal JobJournal Journal { get; }

    private UnixArchiveRecoveryJournal(string path, string? expectedSha256, CancellationToken ct)
    {
        if (!Path.IsPathFullyQualified(path)) throw Fault.New<ArgumentException>(ArchivesMsg.AbsoluteRecoveryJournalRequiredText);
        // The journal folder may be reached through a link (macOS /var, Fedora Atomic /home); pin the folder it actually is.
        parentPath = ArchiveLocalPath.ResolveDirectory(Path.GetDirectoryName(path) ?? throw Fault.New<ArgumentException>(ArchivesMsg.JournalFolderRequiredText));
        leaf = Path.GetFileName(path); path = Path.Combine(parentPath, leaf);
        parent = UnixArchiveNative.PinDirectory(parentPath);
        try
        {
            parentIdentity = UnixFiles.Stat(parent)?.Identity ?? throw UnixArchiveNative.Unavailable();
            file = UnixArchiveNative.Child(parent, leaf, write: true);
            try
            {
                identity = UnixFiles.Stat(file)?.Identity ?? throw UnixArchiveNative.Unavailable();
                // Refuse a journal that a live writer (or another review) still holds. A process this FileCat is starting at
                // the same moment shares a just-closed review's descriptor until it executes (close-on-exec), so the lock
                // is retried briefly before that refusal.
                if (!LockExclusive(UnixArchiveNative.Fd(file), ct))
                    throw Fault.New<IOException>(ArchivesMsg.ArchiveJournalStillUseRetainItText);
                Review();
                var stream = new FileStream(file, FileAccess.ReadWrite, 64 * 1024, isAsync: false);
                try { Journal = JobJournal.ReopenArchiveRecovery(path, stream, expectedSha256 ?? HashCurrent(stream, ct), Review, ct); }
                catch { stream.Dispose(); throw; }
            }
            catch { file.Dispose(); throw; }
        }
        catch { parent.Dispose(); throw; }
    }

    internal static UnixArchiveRecoveryJournal Open(string path, string expectedSha256, CancellationToken ct) => new(path, expectedSha256, ct);
    internal static UnixArchiveRecoveryJournal OpenCurrent(string path, CancellationToken ct) => new(path, null, ct);

    private void Review()
    {
        using var fresh = UnixArchiveNative.PinDirectory(parentPath);
        if (UnixFiles.Stat(fresh)?.Identity != parentIdentity || UnixFiles.Stat(parent)?.Identity != parentIdentity)
            throw Fault.New<IOException>(ArchivesMsg.ArchiveJournalFolderChangedDuringRecoveryText);
        using var named = UnixArchiveNative.Child(parent, leaf);
        var held = UnixFiles.Stat(file);
        if (UnixFiles.Stat(named)?.Identity != identity || held is not { IsRegular: true } || held.Value.Identity != identity ||
            held.Value.Size is <= 0 or > ArchiveWritePolicy.MaxMetadataBytes || ArchiveUnixOuterMetadata.Capture(file).Native.LinkCount != 1)
            throw Fault.New<IOException>(ArchivesMsg.RetainedRecoveryJournalNoLongerReviewedText);
    }

    private static string HashCurrent(Stream stream, CancellationToken ct)
    {
        long length = stream.Length;
        if (length is <= 0 or > ArchiveWritePolicy.MaxMetadataBytes) throw Fault.New<IOException>(ArchivesMsg.ArchiveJournalExceedsItsReviewBoundText);
        stream.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); byte[] buffer = new byte[64 * 1024]; long consumed = 0;
        for (int read; (read = stream.Read(buffer)) != 0;)
        {
            ct.ThrowIfCancellationRequested(); consumed = checked(consumed + read);
            if (consumed > length) throw Fault.New<IOException>(ArchivesMsg.RetainedArchiveJournalChangedDuringReviewText);
            hash.AppendData(buffer, 0, read);
        }
        if (consumed != length || stream.Length != length) throw Fault.New<IOException>(ArchivesMsg.RetainedArchiveJournalChangedDuringReviewText);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public void Dispose() { try { Journal.Dispose(); } finally { parent.Dispose(); } }

    private static bool LockExclusive(int fd, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (Flock(fd, 2 | 4 /* LOCK_EX | LOCK_NB */) == 0) return true;
            if (attempt == 20) return false;
            ct.WaitHandle.WaitOne(100); ct.ThrowIfCancellationRequested();
        }
    }

    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(int fd, int operation);
}
