using FileCat.Core.Archives.Unix;
using FileCat.Core.Edit;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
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

    [Technical]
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
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchDirectoryMustAbsoluteNormalizedText);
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
                throw Fault.New<IOException>(FileSystemMsg.ListingScratchNotStablePrivateLinuxText);
            var btrfs = UnixFiles.BtrfsBinding(held);
            if (btrfs is null && !JournalRecovery.IsLocalExt4(directory, held))
                throw Fault.New<IOException>(FileSystemMsg.ListingScratchLostItsVerifiedBtrfsText);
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
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchParentLeafMustNormalizedText);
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
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchParentNotStablePrivateText);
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
                throw Fault.New<IOException>(FileSystemMsg.CreatedListingScratchNoLongerNamedText);
            var parentBtrfs = UnixFiles.BtrfsBinding(parent);
            var childBtrfs = UnixFiles.BtrfsBinding(child);
            if (parentBtrfs is { } parentBinding &&
                (childBtrfs is not { } childBinding || childBinding.MountId != parentBinding.MountId ||
                 childBinding.SubvolumeId != parentBinding.SubvolumeId || childBinding.Device != parentBinding.Device ||
                 UnixFiles.BtrfsBinding(name) != childBinding) ||
                parentBtrfs is null && !JournalRecovery.IsLocalExt4(parentDirectory, parent))
                throw Fault.New<IOException>(FileSystemMsg.ListingScratchCrossedBtrfsSubvolumeBoundaryText);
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
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchPathNoLongerNamesText);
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
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchNotEmptyRetainedText);
        string parentName = Path.GetDirectoryName(_name)!;
        string leaf = Path.GetFileName(_name);
        // Retirement syncs the parent after unlink; O_PATH descriptors cannot be fsynced.
        using var parent = UnixArchiveNative.PinDirectory(parentName);
        if (UnixFiles.StatChild(parent, leaf)?.Identity != _identity)
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchChangedBeforeRetirementText);
        beforeSetAside?.Invoke();
        // l10n: technical (the name of a folder on its way out)
        string aside = ".filecat-terminal-retiring-" + Guid.NewGuid().ToString("N");
        if (UnixArchiveNative.RenameExclusive(parent, leaf, aside) != 0)
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchCouldNotSetAsideText);
        if (UnixFiles.StatChild(parent, aside)?.Identity != _identity ||
            _btrfsBinding is { } binding && UnixFiles.BtrfsBinding(Path.Join(parentName, aside)) != binding ||
            UnixFiles.StatChild(parent, leaf) is not null ||
            UnixFiles.Stat(_directory)?.Identity != _identity ||
            Directory.EnumerateFileSystemEntries(HeldPath).Any())
        {
            string retained = aside;
            if (UnixArchiveNative.RenameExclusive(parent, aside, leaf) == 0) retained = leaf;
            throw Fault.New<IOException>(FileSystemMsg.ListingScratchRetainedAsText(retained));
        }
        if (UnixExactRemoval.RemoveFolder(parent, aside, _identity.ToString(), RemovalKind.ListingScratch) is { } refusal)
            throw Fault.New<IOException>(Fmt.Sentences(refusal, EditMsg.InspectFolderText(PathValue.Local(Path.Join(parentName, aside)))));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _directory.Dispose();
    }
}
