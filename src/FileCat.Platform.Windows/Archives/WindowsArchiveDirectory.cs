using System.Security.Principal;
using FileCat.Core.Archives;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.State;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows.Archives;

internal enum WindowsArchiveArtifactKind { Stage, Manifest, Provenance }

internal sealed class WindowsArchiveArtifactCreationException : IOException
{
    public WindowsArchiveArtifactCreationException(string retainedPath, Exception inner)
        : this(retainedPath, inner, ArchivesMsg.ArtifactNotAdmittedText(PathValue.Local(retainedPath))) { }

    private WindowsArchiveArtifactCreationException(string retainedPath, Exception inner, LocalizedText text) : base(text.ToString(), inner)
    {
        RetainedPath = retainedPath;
        Fault.Attach(this, text);
    }

    public string RetainedPath { get; } // Evidence only; never cleanup authority.
}

/// <summary>
/// Parent-owned native storage primitives, deliberately unregistered. All ancestors and the chosen directory are
/// pinned without following links. Children use one-component relative opens. Observed NTFS support is not release
/// qualification: provenance, metadata, directory-entry durability and the journaled publication protocol are separate
/// gates. In particular, a successful file flush does not claim power-loss durability of a rename.
/// </summary>
internal sealed partial class WindowsArchiveDirectory : IDisposable, IArchiveDestinationSpace
{
    internal readonly object Gate = new();
    private readonly LocalIconFileLease directory;
    private readonly byte[] privateSecurity;
    private readonly string owner;
    private int children;
    private bool disposed;
    internal SafeFileHandle Handle => directory.LastHandle; // Only while Gate is held and a live owner/child exists.
    public string DisplayPath { get; }
    public FileIdentity Identity { get; }
    public WindowsArchiveVolume Volume { get; }

    private WindowsArchiveDirectory(string path,bool readControl=false)
    {
        if (!OperatingSystem.IsWindows()) throw Fault.New<PlatformNotSupportedException>(ArchivesMsg.WindowsArchiveHandlesRequiredText);
        if (WindowsTokenAuthority.IsHighIntegrity)
            throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.NewArchiveWritesRequireUnelevatedFileCatText);
        if (!Path.IsPathFullyQualified(path)) throw Fault.Attach(new ArgumentException(ArchivesMsg.AbsoluteArchiveDirectoryRequired, nameof(path)), ArchivesMsg.AbsoluteArchiveDirectoryRequiredText);
        DisplayPath = Path.GetFullPath(path);
        directory = (readControl?LocalIconFileLease.TryOpenDirectoryWithSecurity(DisplayPath):
            LocalIconFileLease.TryOpenDirectory(DisplayPath, LeaseLinks.Refuse, removable: true))
            ?? throw Fault.New<IOException>(ArchivesMsg.ArchiveDirectoryCouldNotPinnedWithoutText);
        try
        {
            Volume = WindowsArchiveNative.Volume(Handle);
            Identity = ProtectedHexFile.Identity(Handle);
            using var identity = WindowsIdentity.GetCurrent();
            owner = identity.User?.Value ?? throw Fault.New<UnauthorizedAccessException>(ArchivesMsg.ArchiveOwnerUnavailableText);
            // Applied in FILE_CREATE itself, never after a window of inherited access. No package/AAP/Everyone ACE.
            privateSecurity = WindowsArchiveNative.PrivateSecurityDescriptor(owner);
        }
        catch { directory.Dispose(); throw; }
    }

    public static WindowsArchiveDirectory Open(string path) => new(path);
    internal static WindowsArchiveDirectory OpenLegacyReadOnly(string path) => new(path,readControl:true);

    // A folder below a held anchor: the anchor's lease pins its own path, this lease pins the folders below it.
    private WindowsArchiveDirectory(WindowsArchiveDirectory anchor, LocalIconFileLease below, string displayPath)
    {
        directory = below; DisplayPath = displayPath; owner = anchor.owner; privateSecurity = anchor.privateSecurity;
        try
        {
            // No link is followed below the anchor, so this is the anchor's volume; it is still read, never assumed.
            Volume = WindowsArchiveNative.Volume(Handle);
            if (Volume != anchor.Volume) throw Fault.New<IOException>(ArchivesMsg.FolderBelowArchiveDirectoryAnotherVolumeText);
            Identity = ProtectedHexFile.Identity(Handle);
        }
        catch { directory.Dispose(); throw; }
    }

    /// <summary>
    /// Opens the folder <paramref name="leaves"/> below this held folder without opening this folder's own path again: each
    /// component is opened relative to the one before it, never through a link, and held without delete sharing, exactly as
    /// <see cref="Open"/> holds a full path, while this folder's lease keeps holding the names above it. Every component is
    /// passed to <paramref name="verify"/> as it is opened (with its position), before the next one is opened. The anchor
    /// must stay open while the result is used.
    /// </summary>
    internal WindowsArchiveDirectory OpenBelow(IReadOnlyList<string> leaves, Action<int, SafeFileHandle> verify)
    {
        ArgumentNullException.ThrowIfNull(leaves); ArgumentNullException.ThrowIfNull(verify);
        if (leaves.Count == 0) throw Fault.Attach(new ArgumentException(ArchivesMsg.AtLeastOneFolderBelowAnchor, nameof(leaves)), ArchivesMsg.AtLeastOneFolderBelowAnchorText);
        foreach (string leaf in leaves) ValidateLeaf(leaf);
        lock (Gate)
        {
            EnsureOpen();
            var below = LocalIconFileLease.Below(Handle, leaves, verify);
            return new(this, below, Path.Combine(DisplayPath, Path.Combine([.. leaves])));
        }
    }

    ArchiveSpaceReview IArchiveDestinationSpace.ReviewSpace(string expectedParentIdentity, ArchiveSpaceEstimate estimate, CancellationToken ct)
    {
        lock (Gate)
        {
            EnsureOpen(); ct.ThrowIfCancellationRequested(); VerifyNamespace();
            if (expectedParentIdentity != Identity.ToString()) throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.NeedsReview, ArchivesMsg.SpaceReviewDestinationDifferentRetainedDirectory), ArchivesMsg.SpaceReviewDestinationDifferentRetainedDirectoryText);
            var capacity = FileSystemCapacity.QueryHeldDirectory(Handle, Identity.VolumeSerial);
            ct.ThrowIfCancellationRequested(); VerifyNamespace(); return new(expectedParentIdentity, estimate, capacity);
        }
    }

    public WindowsArchiveFile CreateArtifact(Guid nonce, WindowsArchiveArtifactKind kind, long maximumLength)
        => CreateArtifact(ReserveArtifact(nonce, kind, maximumLength));

    internal ArchiveArtifactReservation ReserveArtifact(Guid nonce, WindowsArchiveArtifactKind kind, long maximumLength)
    {
        if (nonce == Guid.Empty || !Enum.IsDefined(kind)) throw Fault.New<ArgumentException>(ArchivesMsg.InvalidArchiveArtifactScopeText);
        ValidateLimit(kind, maximumLength);
        lock (Gate)
        {
            EnsureOpen(); RequireCapacity(); VerifyNamespace();
            return new(this, nonce, (ArchiveArtifactKind)kind, DisplayPath, Identity.ToString(), maximumLength);
        }
    }

    internal WindowsArchiveFile CreateArtifact(ArchiveArtifactReservation reservation)
    {
        ArgumentNullException.ThrowIfNull(reservation);
        lock (Gate)
        {
            EnsureOpen(); RequireCapacity(); VerifyNamespace(); reservation.Claim(this);
            string leaf = reservation.LeafName;
            int status = TryOpen(Handle, leaf, GenericRead | GenericWrite | Delete | Synchronize | 0x20000 /* READ_CONTROL */,
                ShareRead, Create, NonDirectoryFile | OpenReparsePoint, out var handle,
                (uint)FileAttributes.Normal, privateSecurity);
            if (status < 0)
            {
                handle.Dispose();
                // STATUS_ACCESS_DENIED or STATUS_MEDIA_WRITE_PROTECTED: the folder refused the file, so nothing exists to review.
                if (status is unchecked((int)0xC0000022) or unchecked((int)0xC00000A2))
                    throw ArchiveWriteMessages.DestinationDenied(DisplayPath, readOnly: status == unchecked((int)0xC00000A2));
                throw Error(status, ArchivesMsg.CreateExactExclusivePrivateArchiveArtifactText);
            }
            // Never retry with an unrecorded name or clean up an uncertain post-create object.
            try { return Adopt(handle, leaf, reservation.MaximumLength, artifact: true, writable: true, mayRename: true, createdKind: (WindowsArchiveArtifactKind)reservation.Kind); }
            catch (Exception ex) { throw new WindowsArchiveArtifactCreationException(Path.Combine(DisplayPath, leaf), ex); }
        }
    }

    public WindowsArchiveFile OpenSource([Technical] string leaf, long maximumLength = ArchiveWritePolicy.MaxPhysicalBytes) =>
        OpenExisting(leaf, maximumLength, artifact: false, mayRename: false, expected: null);

    internal void CaptureSource(ArchiveCapturedInputs inputs, int id, string leaf, CancellationToken ct)
    { ArgumentNullException.ThrowIfNull(inputs); ValidateLeaf(leaf); inputs.Capture(id, () => OpenPackingSource(leaf), ct); }

    internal WindowsArchiveFile OpenPackingSource(string leaf)
    {
        var source = OpenSource(leaf, ArchiveWritePolicy.MaxPayloadBytes);
        try { source.BindPackingSource(); return source; }
        catch { source.Dispose(); throw; }
    }

    public WindowsArchiveFile OpenReviewedTarget(string leaf) =>
        OpenExisting(leaf, ArchiveWritePolicy.MaxPhysicalBytes, artifact: false, mayRename: true, expected: null);

    public WindowsArchiveFile OpenRecoveryArtifact(string leaf, FileIdentity expected, WindowsArchiveArtifactKind kind,
        long maximumLength)
    {
        if (!Enum.IsDefined(kind)) throw Fault.New<ArgumentException>(ArchivesMsg.InvalidArchiveArtifactKindText);
        ValidateLimit(kind, maximumLength);
        return OpenExisting(leaf, maximumLength, artifact: true, mayRename: true, expected);
    }

    internal WindowsArchiveFile? OpenRecoveryArtifactOrAbsent(string leaf, FileIdentity expected, WindowsArchiveArtifactKind kind, long maximumLength)
    {
        ValidateLeaf(leaf); ValidateLimit(kind, maximumLength);
        if (!Enum.IsDefined(kind)) throw Fault.New<ArgumentException>(ArchivesMsg.InvalidRecoveryArtifactKindText);
        lock (Gate)
        {
            EnsureOpen(); RequireCapacity(); VerifyNamespace();
            int status = TryOpen(Handle, leaf, GenericRead | Delete | Synchronize | 0x20000, ShareRead, NtFile.Open,
                NonDirectoryFile | OpenReparsePoint, out var handle);
            if (status == NameNotFound) { handle.Dispose(); return null; }
            if (status < 0) { handle.Dispose(); throw Error(status, ArchivesMsg.OpenExactRecoveryArtifactConfirmNameText); }
            return Adopt(handle, leaf, maximumLength, true, false, true, expected, kind);
        }
    }
    /// <summary>
    /// For a target probe: the link count of the regular, non-reparse file named <paramref name="leaf"/> here (a OneDrive
    /// file is a reparse point), opened for its attributes only, without following a reparse point and sharing everything,
    /// so no other program is held up; null when nothing is there. Throws for anything else. Nothing is held afterwards.
    /// </summary>
    internal uint? ProbeExisting(string leaf)
    {
        ValidateLeaf(leaf);
        lock (Gate)
        {
            EnsureOpen();
            int status = TryOpen(Handle, leaf, ReadAttributes | Synchronize, ShareAll, NtFile.Open, NonDirectoryFile | OpenReparsePoint, out var handle);
            using (handle)
            {
                if (status == NameNotFound) return null;
                if (status < 0) throw Error(status, ArchivesMsg.ProbeArchiveTargetText);
                uint links = WindowsArchiveNative.Regular(handle, ArchiveWritePolicy.MaxPhysicalBytes, artifact: false, mayRename: false);
                ArchiveOuterEfs.RequireClear(handle);
                return links;
            }
        }
    }

    /// <summary>
    /// Whether this process may open the file named <paramref name="leaf"/> for writing: refused for a read-only file or one
    /// whose permissions do not allow it. Shares everything and writes nothing; a sharing conflict is the job's to meet.
    /// </summary>
    internal bool MayWrite(string leaf)
    {
        ValidateLeaf(leaf);
        lock (Gate)
        {
            EnsureOpen();
            int status = TryOpen(Handle, leaf, 0x2 /* FILE_WRITE_DATA */ | Synchronize, ShareAll, NtFile.Open, NonDirectoryFile | OpenReparsePoint, out var handle);
            handle.Dispose();
            return status != unchecked((int)0xC0000022) /* STATUS_ACCESS_DENIED */;
        }
    }

    internal void RequireRecoveryNameAbsent(string leaf)
    {
        ValidateLeaf(leaf);
        lock (Gate)
        {
            EnsureOpen(); VerifyNamespace();
            int status = TryOpen(Handle, leaf, ReadAttributes | Synchronize, ShareAll, NtFile.Open, OpenReparsePoint, out var handle);
            handle.Dispose();
            if (status == NameNotFound) return;
            if (status < 0) throw Error(status, ArchivesMsg.ConfirmRecoveryArtifactNameAbsenceText);
            throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.NeedsReview, ArchivesMsg.ProcessedArchiveArtifactNameOccupiedKeep), ArchivesMsg.ProcessedArchiveArtifactNameOccupiedKeepText);
        }
    }

    private WindowsArchiveFile OpenExisting(string leaf, long maximumLength, bool artifact, bool mayRename, FileIdentity? expected)
    {
        ValidateLeaf(leaf); ValidateLimit(WindowsArchiveArtifactKind.Stage, maximumLength);
        lock (Gate)
        {
            EnsureOpen();
            RequireCapacity();
            // Deny existing/future data writers and namespace mutation. Unlike FileShare on Unix, this is a Windows
            // kernel sharing check, including already-open incompatible handles. ADS/provenance still needs rereads.
            var handle = OpenOrThrow(Handle, leaf, GenericRead | Synchronize | 0x20000 | (mayRename ? Delete : 0),
                ShareRead, NtFile.Open, NonDirectoryFile | OpenReparsePoint, ArchivesMsg.OpenHeldArchiveFileText);
            return Adopt(handle, leaf, maximumLength, artifact, writable: false, mayRename, expected);
        }
    }

    private WindowsArchiveFile Adopt(SafeFileHandle handle, string leaf, long maximumLength, bool artifact, bool writable,
        bool mayRename, FileIdentity? expected = null, WindowsArchiveArtifactKind? createdKind = null)
    {
        try
        {
            WindowsArchiveNative.Regular(handle, maximumLength, artifact, mayRename);
            var identity = ProtectedHexFile.Identity(handle);
            if (expected is { } wanted && identity != wanted) throw Fault.New<IOException>(ArchivesMsg.ArchiveArtifactDifferentObjectRetainItText);
            if (artifact) WindowsArchiveNative.RequirePrivateSecurity(handle, owner);
            var result = new WindowsArchiveFile(this, handle, leaf, identity, maximumLength, artifact, writable, mayRename, createdKind);
            children++;
            return result;
        }
        catch { handle.Dispose(); throw; }
    }

    internal void CheckPrivate(SafeFileHandle handle) => WindowsArchiveNative.RequirePrivateSecurity(handle, owner);

    internal void VerifyNamespace()
    {
        using var fresh = LocalIconFileLease.TryOpenDirectory(DisplayPath, LeaseLinks.Refuse, removable: true);
        if (fresh is null || ProtectedHexFile.Identity(fresh.LastHandle) != Identity || ProtectedHexFile.Identity(Handle) != Identity || WindowsArchiveNative.Volume(Handle) != Volume)
            throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.NeedsReview, ArchivesMsg.RetainedArchiveDirectoryChangedPreserveIts), ArchivesMsg.RetainedArchiveDirectoryChangedPreserveItsText);
    }
    internal void RequireName(string leaf, FileIdentity expected)
    {
        // Attribute-only observation permits our existing data/delete access without granting a new data writer.
        using var named = OpenOrThrow(Handle, leaf, 0x80 /* FILE_READ_ATTRIBUTES */ | Synchronize, ShareRead | ShareWrite | ShareDelete,
            NtFile.Open, NonDirectoryFile | OpenReparsePoint, ArchivesMsg.ReviewRetainedArchiveNameText);
        if (ProtectedHexFile.Identity(named) != expected)
            throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.NeedsReview, ArchivesMsg.RetainedArchiveNameNowIdentifiesAnother), ArchivesMsg.RetainedArchiveNameNowIdentifiesAnotherText);
    }

    internal void ReleaseChild()
    {
        // Called with Gate held. Disposing the directory owner cannot invalidate its outstanding child leases.
        children--;
        if (disposed && children == 0) directory.Dispose();
    }

    private static void ValidateLimit(WindowsArchiveArtifactKind kind, long maximumLength)
    {
        if (maximumLength < 0 || maximumLength > (kind == WindowsArchiveArtifactKind.Stage
                ? ArchiveWritePolicy.MaxPhysicalBytes : ArchiveWritePolicy.MaxMetadataBytes))
            throw new ArgumentOutOfRangeException(nameof(maximumLength));
    }

    internal static void ValidateLeaf(string leaf)
    {
        ArgumentNullException.ThrowIfNull(leaf);
        if (leaf.Length is < 1 or > 255 || leaf is "." or ".." || leaf[^1] is '.' or ' ' ||
            leaf.Any(c => c < 32 || c == 127 || "<>:\"/\\|?*".Contains(c)))
            throw Fault.Attach(new ArgumentException(ArchivesMsg.SingleUnambiguousWindowsFilenameRequired, nameof(leaf)), ArchivesMsg.SingleUnambiguousWindowsFilenameRequiredText);
        for (int i = 0; i < leaf.Length; i++)
            if (char.IsSurrogate(leaf[i]) && (!char.IsHighSurrogate(leaf[i]) || ++i == leaf.Length || !char.IsLowSurrogate(leaf[i])))
                throw Fault.Attach(new ArgumentException(ArchivesMsg.WindowsFilenameHasInvalidUnicode, nameof(leaf)), ArchivesMsg.WindowsFilenameHasInvalidUnicodeText);
        string stem = leaf.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            "123456789¹²³".Contains(stem[3]))
            throw Fault.Attach(new ArgumentException(ArchivesMsg.WindowsDeviceNameCannotArchiveFilename, nameof(leaf)), ArchivesMsg.WindowsDeviceNameCannotArchiveFilenameText);
    }

    private void EnsureOpen() => ObjectDisposedException.ThrowIf(disposed, this);
    private void RequireCapacity()
    {
        // This local bound is additional to (not a substitute for) the worker/job-wide input lease reservation.
        if (children >= 16) throw Fault.Attach(new ArchiveWriteException(ArchiveWriteReason.BudgetExceeded, ArchivesMsg.TooManyArchiveFileLeasesOpen), ArchivesMsg.TooManyArchiveFileLeasesOpenText);
    }
    public void Dispose()
    {
        lock (Gate)
        {
            if (disposed) return;
            disposed = true;
            if (children == 0) directory.Dispose();
        }
    }
}
