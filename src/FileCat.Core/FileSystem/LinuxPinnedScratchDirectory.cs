using FileCat.Core.Archives.Unix;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>
/// A private local directory held open for a terminal session's named, delete-on-close listing files.
/// File paths under <see cref="HeldPath"/> resolve through this descriptor even if another process
/// renames or replaces the directory's displayed name. The holder keeps the directory alive.
/// </summary>
public sealed class LinuxPinnedScratchDirectory : IDisposable
{
    private readonly string _name;
    private readonly SafeFileHandle _directory;
    private readonly FileIdentity _identity;
    private readonly ulong _mount;
    private readonly LinuxBtrfsBinding? _btrfsBinding;
    private bool _disposed;

    private LinuxPinnedScratchDirectory(string name, SafeFileHandle directory, FileIdentity identity, ulong mount,
        LinuxBtrfsBinding? btrfsBinding)
    {
        _name = name;
        _directory = directory;
        _identity = identity;
        _mount = mount;
        _btrfsBinding = btrfsBinding;
    }

    public string HeldPath
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return "/proc/self/fd/" + checked((int)_directory.DangerousGetHandle()).ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    public static LinuxPinnedScratchDirectory Open(string directory)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(directory) || directory != Path.GetFullPath(directory))
            throw new IOException("The listing scratch directory must be absolute and normalized.");
        PathUtil.RefuseAmbiguousUnixName(directory);
        var held = LinuxCopyArtifact.OpenAbsoluteDirectory(directory);
        try
        {
            var facts = UnixFiles.Stat(held);
            var named = UnixFiles.Stat(directory);
            ulong? mount = UnixFiles.LinuxMountId(held);
            if (facts is not { IsDirectory: true, IsLink: false } current ||
                current.Owner != UnixPermissions.CurrentUserId || current.Mode != 0x1c0 ||
                named?.Identity != current.Identity || mount is null ||
                UnixFiles.LinuxMountId(directory) != mount ||
                !LinuxGuardedStateVolume.Matches(directory, held))
                throw new IOException("The listing scratch is not a stable private Linux ext4 or Btrfs directory.");
            var btrfs = UnixFiles.BtrfsBinding(held);
            if (btrfs is null && !JournalRecovery.IsLocalExt4(directory, held))
                throw new IOException("The listing scratch lost its verified Btrfs binding.");
            return new LinuxPinnedScratchDirectory(directory, held, current.Identity, mount.Value, btrfs);
        }
        catch { held.Dispose(); throw; }
    }

    /// <summary>Create one new private session directory relative to a held local parent.</summary>
    public static LinuxPinnedScratchDirectory Create(string parentDirectory, string leaf)
        => CreateCore(parentDirectory, leaf, null);

    internal static LinuxPinnedScratchDirectory CreateCore(string parentDirectory, string leaf, Action? afterPin)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (!Path.IsPathFullyQualified(parentDirectory) || parentDirectory != Path.GetFullPath(parentDirectory) ||
            string.IsNullOrEmpty(leaf) || leaf is "." or ".." ||
            !string.Equals(Path.GetFileName(leaf), leaf, StringComparison.Ordinal))
            throw new IOException("The listing scratch parent and leaf must be normalized local paths.");
        PathUtil.RefuseAmbiguousUnixName(parentDirectory);
        PathUtil.RefuseAmbiguousUnixName(leaf);
        using var parent = UnixArchiveNative.PinDirectory(parentDirectory);
        var parentFacts = UnixFiles.Stat(parent);
        ulong? mount = UnixFiles.LinuxMountId(parent);
        if (parentFacts is not { IsDirectory: true, IsLink: false } current ||
            current.Owner != UnixPermissions.CurrentUserId || current.Mode != 0x1c0 ||
            UnixFiles.Stat(parentDirectory)?.Identity != current.Identity ||
            mount is null || UnixFiles.LinuxMountId(parentDirectory) != mount ||
            !LinuxGuardedStateVolume.Matches(parentDirectory, parent))
            throw new IOException("The listing scratch parent is not a stable private Linux ext4 or Btrfs directory.");
        afterPin?.Invoke();
        var child = UnixArchiveNative.CreateEditDirectory(parent, leaf, UnixPermissions.CurrentUserId,
            CancellationToken.None);
        try
        {
            string name = Path.Join(parentDirectory, leaf);
            var facts = UnixFiles.Stat(child);
            if (facts is not { IsDirectory: true, IsLink: false } created ||
                created.Owner != UnixPermissions.CurrentUserId || created.Mode != 0x1c0 ||
                UnixFiles.StatChild(parent, leaf)?.Identity != created.Identity ||
                UnixFiles.Stat(parentDirectory)?.Identity != current.Identity ||
                UnixFiles.Stat(name)?.Identity != created.Identity ||
                UnixFiles.LinuxMountId(child) != mount || UnixFiles.LinuxMountId(name) != mount)
                throw new IOException("The created listing scratch is no longer named under its held parent.");
            var parentBtrfs = UnixFiles.BtrfsBinding(parent);
            var childBtrfs = UnixFiles.BtrfsBinding(child);
            if (parentBtrfs is { } parentBinding &&
                (childBtrfs is not { } childBinding || childBinding.MountId != parentBinding.MountId ||
                 childBinding.SubvolumeId != parentBinding.SubvolumeId || childBinding.Device != parentBinding.Device ||
                 UnixFiles.BtrfsBinding(name) != childBinding) ||
                parentBtrfs is null && !JournalRecovery.IsLocalExt4(parentDirectory, parent))
                throw new IOException("The listing scratch crossed a Btrfs subvolume boundary.");
            return new LinuxPinnedScratchDirectory(name, child, created.Identity, mount.Value, childBtrfs);
        }
        catch { child.Dispose(); throw; }
    }

    /// <summary>Refuse name-based cleanup after the directory or any mount on its path changed.</summary>
    public void VerifyNamed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var held = UnixFiles.Stat(_directory);
        var named = UnixFiles.Stat(_name);
        if (held is not { IsDirectory: true, IsLink: false } current || current.Identity != _identity ||
            current.Owner != UnixPermissions.CurrentUserId || current.Mode != 0x1c0 ||
            named?.Identity != _identity || UnixFiles.LinuxMountId(_directory) != _mount ||
            UnixFiles.LinuxMountId(_name) != _mount ||
            _btrfsBinding is { } binding &&
            (UnixFiles.BtrfsBinding(_directory) != binding || UnixFiles.BtrfsBinding(_name) != binding))
            throw new IOException("The listing scratch path no longer names its held private directory.");
    }

    /// <summary>Retire only this empty held directory from its held parent; retain uncertain names for review.</summary>
    public void RemoveEmptyNamed()
    {
        RemoveEmptyNamedCore(null);
    }

    internal void RemoveEmptyNamedCore(Action? beforeSetAside)
    {
        VerifyNamed();
        if (Directory.EnumerateFileSystemEntries(HeldPath).Any())
            throw new IOException("The listing scratch is not empty and was retained.");
        string parentName = Path.GetDirectoryName(_name)!;
        string leaf = Path.GetFileName(_name);
        // Retirement syncs the parent after unlink; O_PATH descriptors cannot be fsynced.
        using var parent = UnixArchiveNative.PinDirectory(parentName);
        if (UnixFiles.StatChild(parent, leaf)?.Identity != _identity)
            throw new IOException("The listing scratch changed before retirement.");
        beforeSetAside?.Invoke();
        string aside = ".filecat-terminal-retiring-" + Guid.NewGuid().ToString("N");
        if (UnixArchiveNative.RenameExclusive(parent, leaf, aside) != 0)
            throw new IOException("The listing scratch could not be set aside without replacement.");
        if (UnixFiles.StatChild(parent, aside)?.Identity != _identity ||
            _btrfsBinding is { } binding && UnixFiles.BtrfsBinding(Path.Join(parentName, aside)) != binding ||
            UnixFiles.StatChild(parent, leaf) is not null ||
            UnixFiles.Stat(_directory)?.Identity != _identity ||
            Directory.EnumerateFileSystemEntries(HeldPath).Any())
        {
            string retained = aside;
            if (UnixArchiveNative.RenameExclusive(parent, aside, leaf) == 0) retained = leaf;
            throw new IOException("The listing scratch changed during retirement; retained as " + retained + ".");
        }
        string? refusal = UnixExactRemoval.RemoveFolder(parent, aside, _identity.ToString(), "listing scratch");
        if (refusal is not null) throw new IOException(refusal + "; inspect " + Path.Join(parentName, aside) + ".");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _directory.Dispose();
    }
}
