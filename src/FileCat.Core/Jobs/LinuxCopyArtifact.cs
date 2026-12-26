using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

/// <summary>Retains the file created by one reviewed copy until the executor confirms its outcome.</summary>
internal sealed partial class LinuxCopyArtifact : IDisposable
{
    private readonly JobJournal _journal;
    private readonly string _source;
    private readonly string _destination;
    private readonly string _path;
    private readonly string _parentPath;
    private readonly bool _anonymous;
    private readonly DestinationPathReview _review;
    private readonly IReadOnlyDictionary<string, FileIdentity>? _knownFolders;
    private readonly SafeFileHandle _parent;
    private SafeFileHandle? _file;
    private SafeFileHandle? _sourceFile;
    private UnixStat? _sourceFacts;
    private FileIdentity? _identity;
    private bool _confirmed;
    private bool _published;

    internal LinuxCopyArtifact(JobJournal journal, string source, string destination, string path,
        DestinationPathReview review, bool anonymous, IReadOnlyDictionary<string, FileIdentity>? knownFolders = null)
    {
        _journal = journal;
        _source = source;
        _destination = destination;
        _path = path;
        _parentPath = Path.GetDirectoryName(path)!;
        _anonymous = anonymous;
        _review = review;
        _knownFolders = knownFolders;
        _parent = PinParent(review, _parentPath, knownFolders);
    }

    internal bool Created { get; private set; }
    internal bool Anonymous => _anonymous;
    internal bool Published => _published;
    internal long Size => _file is not null && UnixFiles.Stat(_file) is { IsRegular: true } facts &&
        facts.Identity == _identity ? facts.Size : throw Fault.New<IOException>(JobsMsg.HeldCopyArtifactChangedText);

    internal SafeFileHandle Create()
    {
        string leaf = _anonymous ? "." : Path.GetFileName(_path);
        // An unnamed stage has no directory entry to substitute between verification and publication.
        // O_TMPFILE requires a writable descriptor and is qualified on the destination filesystem.
        int flags = _anonymous ? 0x400000 /* __O_TMPFILE */ | LinuxOpenFlags.Current.Directory | 2 | LinuxOpenFlags.CloseOnExec
            : 1 | 0x40 | 0x80 | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec;
        int fd = OpenAt(checked((int)_parent.DangerousGetHandle()), leaf, flags, 0x180);
        if (fd < 0)
        {
            int error = Marshal.GetLastPInvokeError();
            var reason = _anonymous && error is 22 or 95
                ? JobsMsg.UnnamedStagingNotSupportedText(error)
                : JobsMsg.CopyArtifactNotCreatedText(error);
            throw Fault.Attach(new IOException(reason.ToString(), error), reason);
        }
        Created = true;
#if FILECAT_TEST_HOOKS
        // Release-test-only barrier for death after exclusive name creation but before the identity receipt.
        if (!_anonymous && Environment.GetEnvironmentVariable("FILECAT_COPY_BEFORE_RECEIPT_BARRIER") is { Length: > 0 } release)
        {
            File.WriteAllText(release + ".ready", string.Empty);
            while (!File.Exists(release)) Thread.Sleep(10);
        }
#endif
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    internal void Record(SafeFileHandle file)
    {
        Created = true;
        if (UnixFiles.Stat(file) is not { IsRegular: true } facts)
            throw Fault.New<IOException>(JobsMsg.CopyArtifactsNativeIdentityUnavailableText);
        // Keep the inode live after CopyFile closes its stream. A replacement at the name cannot reuse it.
        _file = UnixArchiveNative.Duplicate(file);
        _identity = facts.Identity;
        if (_anonymous) _journal.CopyAnonymousArtifactCreated(_source, _destination, facts.Identity.ToString());
        else _journal.CopyArtifactCreated(_source, _destination, _path, facts.Identity.ToString(),
            UnixFiles.LinuxBirthStamp(file), _sourceFacts?.Size);
#if FILECAT_TEST_HOOKS
        // Release-test-only process-death barrier: the journal is durable and no copy byte was written yet.
        // The shipping build has no environment variable lookup or wait at this point.
        if (!_anonymous && Environment.GetEnvironmentVariable("FILECAT_COPY_AFTER_RECEIPT_BARRIER") is { Length: > 0 } release)
        {
            File.WriteAllText(release + ".ready", string.Empty);
            while (!File.Exists(release)) Thread.Sleep(10);
        }
#endif
    }

    internal void RecordSource(SafeFileHandle file, SourcePathReview? approved)
    {
        if (UnixFiles.Stat(file) is not { IsRegular: true } facts)
            throw Fault.New<IOException>(JobsMsg.OpenedCopySourceNotOrdinaryFileText);
        if (approved is not null &&
            (approved.Identity is null || approved.Identity != facts.Identity.ToString() ||
             approved.MountId is null || approved.MountId != UnixFiles.LinuxMountId(file) ||
             approved.Info.Size != facts.Size ||
             approved.Info.ModifiedUtc != File.GetLastWriteTimeUtc(file)))
            throw Fault.New<IOException>(JobsMsg.OpenedCopySourceNoLongerMatchesText);
        _sourceFile?.Dispose();
        _sourceFile = UnixArchiveNative.Duplicate(file);
        _sourceFacts = facts;
    }

    internal bool SourceStillOpened() => _sourceFile is not null && _sourceFacts is { } facts &&
        UnixFiles.Stat(_sourceFile) == facts;

    internal bool IsNamedAt(string name)
    {
        if (_identity is not { } identity ||
            !string.Equals(Path.GetDirectoryName(name), _parentPath, StringComparison.Ordinal)) return false;
        if (_anonymous && !_published && name == _path)
            return _file is not null && UnixFiles.Stat(_file) is { IsRegular: true } held &&
                held.Identity == identity && held.LinkCount == 0;
        return UnixFiles.StatChild(_parent, Path.GetFileName(name)) is { IsRegular: true } actual &&
            actual.Identity == identity;
    }

    internal bool ParentStillNamed()
    {
        try
        {
            using var fresh = PinParent(_review, _parentPath, _knownFolders);
            return UnixFiles.Stat(fresh)?.Identity == UnixFiles.Stat(_parent)?.Identity;
        }
        catch (IOException) { return false; }
    }

    /// <summary>Inspect one receipt through held, no-follow directory handles. This is only a snapshot.</summary>
    internal static CopyArtifactPresence ObserveRecorded(string path, string identity, string? birthStamp = null)
    {
        try
        {
            string parentPath = Path.GetDirectoryName(path) ?? throw Fault.New<IOException>(JobsMsg.CopyArtifactHasNoParentText);
            string leaf = Path.GetFileName(path);
            if (leaf.Length == 0 || leaf is "." or ".." || leaf.Contains('/'))
                return CopyArtifactPresence.Unavailable;
            PathUtil.RefuseAmbiguousUnixName(leaf);
            using var parent = OpenAbsoluteDirectory(parentPath);
            var before = UnixFiles.Stat(parent);
            ulong? mount = UnixFiles.LinuxMountId(parent);
            int fd = OpenAt(checked((int)parent.DangerousGetHandle()), leaf,
                0x200000 | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
            if (fd < 0) return CopyArtifactPresence.Unavailable;
            using var held = new SafeFileHandle(fd, ownsHandle: true);
            var entry = UnixFiles.Stat(held);
            string? observedBirth = birthStamp is null ? null : UnixFiles.LinuxBirthStamp(held);
            var named = UnixFiles.StatChild(parent, leaf);
            using var current = OpenAbsoluteDirectory(parentPath);
            if (before is null || mount is null || UnixFiles.Stat(current)?.Identity != before.Value.Identity ||
                UnixFiles.LinuxMountId(current) != mount || named?.Identity != entry?.Identity)
                return CopyArtifactPresence.Unavailable;
            if (entry is null) return CopyArtifactPresence.Unavailable;
            return entry.Value.IsRegular && entry.Value.Identity.ToString() == identity &&
                (birthStamp is null || observedBirth == birthStamp)
                ? CopyArtifactPresence.Matching : CopyArtifactPresence.Different;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return CopyArtifactPresence.Unavailable;
        }
    }

    internal static SafeFileHandle OpenAbsoluteDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw Fault.New<IOException>(JobsMsg.CopyArtifactPathNotAbsoluteText);
        var held = OpenDirectory("/", DirectoryFlags);
        try
        {
            foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var child = OpenDirectory(part, DirectoryFlags, held);
                held.Dispose();
                held = child;
            }
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    internal string Hash(Action<long> progress, CancellationToken ct)
    {
        if (_file is null) throw Fault.New<IOException>(JobsMsg.CopyArtifactHasNoHeldFileText);
        long length = Size;
        string digest = HashHeld(_file, length, progress, ct);
        if (Size != length) throw Fault.New<IOException>(JobsMsg.HeldCopyArtifactChangedDuringVerificationText);
        return digest;
    }

    internal bool WriteOriginMark(string mark) => _file is not null &&
        UnixFileOperations.WriteLinuxOriginMark(_file, mark);

    internal void Flush()
    {
        if (_file is null) throw Fault.New<IOException>(JobsMsg.CopyArtifactHasNoHeldFileText);
        RandomAccess.FlushToDisk(_file);
    }

    internal string HashSource(Action<long> progress, CancellationToken ct)
    {
        if (_sourceFile is null || _sourceFacts is not { } facts || !SourceStillOpened())
            throw Fault.New<IOException>(JobsMsg.HeldCopySourceChangedBeforeVerificationText);
        string digest = HashHeld(_sourceFile, facts.Size, progress, ct);
        if (!SourceStillOpened()) throw Fault.New<IOException>(JobsMsg.HeldCopySourceChangedDuringVerificationText);
        return digest;
    }

    private static string HashHeld(SafeFileHandle file, long length, Action<long> progress, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[64 * 1024];
        for (long offset = 0; offset < length;)
        {
            ct.ThrowIfCancellationRequested();
            int read = RandomAccess.Read(file, buffer.AsSpan(0, (int)Math.Min(buffer.Length, length - offset)), offset);
            if (read <= 0) throw Fault.New<IOException>(JobsMsg.HeldCopyFileEndedDuringVerificationText);
            sha.AppendData(buffer, 0, read);
            offset += read;
            progress(offset);
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    internal void PublishNoReplace(string target)
    {
        if (!_anonymous) throw Fault.New<InvalidOperationException>(JobsMsg.DirectCopyAlreadyHasItsReviewedText);
        if (!string.Equals(Path.GetDirectoryName(target), _parentPath, StringComparison.Ordinal))
            throw Fault.New<IOException>(JobsMsg.CopyPublicationChangedItsReviewedDirectoryText);
        int directory = checked((int)_parent.DangerousGetHandle());
        if (LinkAt(checked((int)_file!.DangerousGetHandle()), "", directory, Path.GetFileName(target), 0x1000) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            throw Fault.Attach(new IOException(JobsMsg.CannotPublishReviewedCopyWithoutReplacing(error), error), JobsMsg.CannotPublishReviewedCopyWithoutReplacingText(error));
        }
        _published = true;
        if (!IsNamedAt(target))
        {
            _journal.RequireRecovery();
            throw Fault.New<IOException>(JobsMsg.PublishedCopyCannotIdentifiedAtItsText);
        }
        // The navigation descriptor is O_PATH and cannot be fsync'ed. Open the same held directory
        // for reading, prove its identity, then persist the new directory entry.
        int syncFd = OpenAt(directory, ".", LinuxOpenFlags.Current.Directory |
            LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
        if (syncFd < 0) throw Fault.Attach(new IOException(JobsMsg.PublishedCopyDirectoryCannotOpenedSync, Marshal.GetLastPInvokeError()), JobsMsg.PublishedCopyDirectoryCannotOpenedSyncText);
        using var sync = new SafeFileHandle(syncFd, ownsHandle: true);
        if (UnixFiles.Stat(sync)?.Identity != UnixFiles.Stat(_parent)?.Identity)
            throw Fault.New<IOException>(JobsMsg.PublishedCopyDirectoryChangedBeforeSyncText);
        UnixArchiveNative.SyncDirectory(sync);
    }

    internal void Confirm() => _confirmed = true;

    internal static FileIdentity BindExistingDirectory(DestinationPathReview review, string path,
        Dictionary<string, FileIdentity> knownFolders, string? expectedIdentity = null)
    {
        using var held = PinParent(review, path, knownFolders);
        var identity = UnixFiles.Stat(held) is { IsDirectory: true } facts ? facts.Identity
            : throw Fault.New<IOException>(JobsMsg.ExistingDestinationFolderUnavailableText);
        if (expectedIdentity is not null && identity.ToString() != expectedIdentity)
            throw Fault.New<IOException>(JobsMsg.ReviewedExistingDestinationFolderChangedText);
        knownFolders[path] = identity;
        return identity;
    }

    internal static FileIdentity CreateCopyDirectory(DestinationPathReview review, JobJournal journal,
        string path, Dictionary<string, FileIdentity> knownFolders)
    {
        string parentPath = Path.GetDirectoryName(path) ?? throw Fault.New<IOException>(JobsMsg.CopyFolderHasNoParentText);
        string leaf = Path.GetFileName(path);
        if (leaf.Length == 0 || leaf is "." or ".." || leaf.Contains('/') || leaf.Contains('\0'))
            throw Fault.New<IOException>(JobsMsg.CopyFolderHasAmbiguousNameText);
        PathUtil.RefuseAmbiguousUnixName(leaf);
        using var parent = PinParent(review, parentPath, knownFolders);
        int parentFd = checked((int)parent.DangerousGetHandle());
        if (MkdirAt(parentFd, leaf, 0x1c0) != 0)
            throw Fault.Attach(new IOException(JobsMsg.ReviewedCopyFolderCouldNotCreated, Marshal.GetLastPInvokeError()), JobsMsg.ReviewedCopyFolderCouldNotCreatedText);
        try
        {
            using var child = OpenDirectory(leaf, DirectoryFlags, parent);
            if (UnixFiles.LinuxMountId(child) != review.MountId)
                throw Fault.New<IOException>(JobsMsg.CreatedCopyFolderChangedLinuxMountsText);
            var identity = UnixFiles.Stat(child) is { IsDirectory: true } facts ? facts.Identity
                : throw Fault.New<IOException>(JobsMsg.CreatedCopyFolderCouldNotIdentifiedText);
            journal.CopyDestinationDirectoryCreated(path, identity.ToString());
            knownFolders[path] = identity;
            using var fresh = PinParent(review, path, knownFolders);
            if (UnixFiles.Stat(fresh)?.Identity != identity)
                throw Fault.New<IOException>(JobsMsg.CreatedCopyFolderChangedBeforeItsText);
            return identity;
        }
        catch
        {
            journal.RequireRecovery();
            throw;
        }
    }

    internal static void SetDirectoryTime(DestinationPathReview review, string path,
        IReadOnlyDictionary<string, FileIdentity> knownFolders, DateTime modifiedUtc)
    {
        using var pinned = PinParent(review, path, knownFolders);
        int fd = OpenAt(checked((int)pinned.DangerousGetHandle()), ".", LinuxOpenFlags.Current.Directory |
            LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
        if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.ReviewedCopyFolderCannotOpenedMetadata, Marshal.GetLastPInvokeError()), JobsMsg.ReviewedCopyFolderCannotOpenedMetadataText);
        using var writable = new SafeFileHandle(fd, ownsHandle: true);
        if (UnixFiles.Stat(writable)?.Identity != UnixFiles.Stat(pinned)?.Identity)
            throw Fault.New<IOException>(JobsMsg.ReviewedCopyFolderChangedBeforeMetadataText);
        File.SetLastWriteTimeUtc(writable, modifiedUtc);
    }

    internal static string CreateDestinationDirectory(DestinationPathReview review, JobJournal journal, Action check)
    {
        if (!review.CreatesDirectory) throw Fault.Attach(new ArgumentException(JobsMsg.ReviewedFolderAlreadyExists, nameof(review)), JobsMsg.ReviewedFolderAlreadyExistsText);
        string current = review.ExistingAncestor;
        string relative = Path.GetRelativePath(current, review.Directory);
        var held = PinParent(review, current);
        bool anyCreated = false;
        try
        {
            foreach (string leaf in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                check();
                if (leaf is "." or ".." || leaf.Contains('\0'))
                    throw Fault.New<IOException>(JobsMsg.DestinationFolderHasAmbiguousComponentText);
                PathUtil.RefuseAmbiguousUnixName(leaf);
                int result = MkdirAt(checked((int)held.DangerousGetHandle()), leaf, 0x1ff);
                if (result != 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    throw Fault.Attach(new IOException(JobsMsg.ReviewedDestinationFolderCouldNotCreated(error), error), JobsMsg.ReviewedDestinationFolderCouldNotCreatedText(error));
                }
                anyCreated = true;
                bool recorded = false;
                try
                {
                    current = Path.Join(current, leaf);
                    var child = OpenDirectory(leaf, DirectoryFlags, held);
                    try
                    {
                        if (UnixFiles.LinuxMountId(child) != review.MountId)
                            throw Fault.New<IOException>(JobsMsg.CreatedDestinationFolderChangedLinuxMountsText);
                        string identity = UnixFiles.Stat(child)?.Identity.ToString() ??
                            throw Fault.New<IOException>(JobsMsg.CreatedDestinationFolderCouldNotIdentifiedText);
                        journal.CopyDestinationDirectoryCreated(current, identity);
                        recorded = true;
                    }
                    catch { child.Dispose(); throw; }
                    held.Dispose();
                    held = child;
                }
                finally { if (!recorded) journal.RequireRecovery(); }
            }
            return UnixFiles.Stat(held)?.Identity.ToString() ??
                throw Fault.New<IOException>(JobsMsg.ReviewedDestinationFolderUnavailableText);
        }
        catch
        {
            if (anyCreated) journal.RequireRecovery();
            throw;
        }
        finally { held.Dispose(); }
    }

    public void Dispose()
    {
        _sourceFile?.Dispose();
        _file?.Dispose();
        _parent.Dispose();
        if (Created && !_confirmed && (!_anonymous || _published)) _journal.RequireRecovery();
    }

    private static SafeFileHandle PinParent(DestinationPathReview review, string parentPath,
        IReadOnlyDictionary<string, FileIdentity>? knownFolders = null)
    {
        string root = review.CreatesDirectory ? review.ExistingAncestor : review.Directory;
        string relative = Path.GetRelativePath(root, parentPath);
        if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw Fault.New<IOException>(JobsMsg.CopyArtifactOutsideReviewedDestinationText);
        var held = OpenDirectory("/", DirectoryFlags);
        try
        {
            foreach (string leaf in root.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var child = OpenDirectory(leaf, DirectoryFlags, held);
                held.Dispose();
                held = child;
            }
            if (review.Identity is null || UnixFiles.Stat(held)?.Identity.ToString() != review.Identity)
                throw Fault.New<IOException>(JobsMsg.ReviewedDestinationFolderChangedBeforeCopyText);
            if (review.MountId is null || UnixFiles.LinuxMountId(held) != review.MountId)
                throw Fault.New<IOException>(JobsMsg.ReviewedDestinationChangedLinuxMountsText);
            if (relative != ".")
            {
                string current = root;
                foreach (string leaf in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    var child = OpenDirectory(leaf, DirectoryFlags, held);
                    held.Dispose();
                    held = child;
                    current = Path.Join(current, leaf);
                    if (UnixFiles.LinuxMountId(held) != review.MountId)
                        throw Fault.New<IOException>(JobsMsg.CopyDestinationCrossedLinuxMountText);
                    if (knownFolders?.TryGetValue(current, out var identity) == true &&
                        UnixFiles.Stat(held)?.Identity != identity)
                        throw Fault.New<IOException>(JobsMsg.ReviewedDestinationFolderChangedText);
                }
            }
            return held;
        }
        catch { held.Dispose(); throw; }
    }

    private static int DirectoryFlags => 0x200000 | LinuxOpenFlags.Current.Directory |
        LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec;

    private static SafeFileHandle OpenDirectory(string leaf, int flags, SafeFileHandle? parent = null)
    {
        if (parent is null && leaf != "/" || parent is not null &&
            (leaf.Length == 0 || leaf is "." or ".." || leaf.Contains('/') || leaf.Contains('\0')))
            throw Fault.New<IOException>(JobsMsg.CopyDestinationHasAmbiguousDirectoryComponentText);
        if (parent is not null) PathUtil.RefuseAmbiguousUnixName(leaf);
        int fd = OpenAt(parent is null ? -100 : checked((int)parent.DangerousGetHandle()), leaf, flags, 0);
        if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.ReviewedCopyDestinationCannotOpenedThrough,
            Marshal.GetLastPInvokeError()), JobsMsg.ReviewedCopyDestinationCannotOpenedThroughText);
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);

    [LibraryImport("libc", EntryPoint = "linkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinkAt(int sourceDirectory, string source, int destinationDirectory, string target, int flags);

    [LibraryImport("libc", EntryPoint = "mkdirat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int MkdirAt(int directory, string leaf, uint mode);
}
