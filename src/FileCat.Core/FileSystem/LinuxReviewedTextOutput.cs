using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Archives.Unix;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.FileSystem;

/// <summary>Save a new text report on local ext4 without exposing a partial name or following a selected path link.</summary>
internal static partial class LinuxReviewedTextOutput
{
    internal static void SaveNew(string destination, string text, Action checkpoint,
        Action published, CancellationToken cancellation, Action? beforePublish = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        SaveNewCore(destination, stage =>
        {
            byte[] content = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
                .Concat(Encoding.UTF8.GetBytes(text)).ToArray();
            WriteBytes(stage, content, checkpoint, cancellation);
        }, checkpoint, published, cancellation, beforePublish);
    }

    /// <summary>Publish already encoded bounded text without another encoding or a named stage.</summary>
    internal static void SaveNewBytes(string destination, ReadOnlyMemory<byte> content, Action checkpoint,
        Action published, CancellationToken cancellation, Action? beforePublish = null)
        => SaveNewCore(destination, stage => WriteBytes(stage, content, checkpoint, cancellation),
            checkpoint, published, cancellation, beforePublish);

    private static void WriteBytes(SafeFileHandle stage, ReadOnlyMemory<byte> content, Action checkpoint,
        CancellationToken cancellation)
    {
        const int chunk = 64 * 1024;
        for (int offset = 0; offset < content.Length; offset += chunk)
        {
            cancellation.ThrowIfCancellationRequested();
            checkpoint();
            RandomAccess.Write(stage, content.Span.Slice(offset, Math.Min(chunk, content.Length - offset)), offset);
        }
    }

    /// <summary>Stream a potentially large operation report into the same unnamed stage and new-name claim.</summary>
    internal static void SaveNewLines(string destination, Action<TextWriter> write, Action checkpoint,
        Action published, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(write);
        SaveNewCore(destination, stage =>
        {
            using var stream = new FileStream(UnixArchiveNative.Duplicate(stage), FileAccess.Write, 64 * 1024, isAsync: false);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), 64 * 1024, leaveOpen: true);
            write(writer);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }, checkpoint, published, cancellation, beforePublish: null);
    }

    /// <summary>Build a complete streamed export, such as a ZIP bundle, before claiming its visible name.</summary>
    internal static void SaveNewStream(string destination, Action<Stream> write, Action checkpoint,
        Action published, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(write);
        SaveNewCore(destination, stage =>
        {
            using var stream = new FileStream(UnixArchiveNative.Duplicate(stage), FileAccess.Write, 64 * 1024,
                isAsync: false);
            write(stream);
            stream.Flush(flushToDisk: true);
        }, checkpoint, published, cancellation, beforePublish: null);
    }

    /// <summary>Publish a caller-written file through a held ext4 parent and an unnamed stage.</summary>
    internal static void SaveNewStage(string destination, Action<SafeFileHandle> write, Action checkpoint,
        Action published, CancellationToken cancellation, DestinationPathReview? approved = null,
        Action? beforePublish = null) =>
        SaveNewCore(destination, write, checkpoint, published, cancellation, beforePublish, approved);

    private static void SaveNewCore(string destination, Action<SafeFileHandle> write, Action checkpoint,
        Action published, CancellationToken cancellation, Action? beforePublish,
        DestinationPathReview? approved = null)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        ArgumentNullException.ThrowIfNull(write);
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(published);
        if (!Path.IsPathFullyQualified(destination) || destination != Path.GetFullPath(destination))
            throw Fault.New<IOException>(FileSystemMsg.ChooseAbsoluteNormalizedOutputPathText);
        PathUtil.RefuseAmbiguousUnixName(destination);
        string parentPath = Path.GetDirectoryName(destination)
            ?? throw Fault.New<IOException>(FileSystemMsg.OutputPathHasNoParentDirectoryText);
        string leaf = Path.GetFileName(destination);
        UnixArchiveNative.Leaf(leaf);
        if (approved is not null &&
            (approved.CreatesDirectory || approved.Directory != parentPath ||
             !approved.Matches(new UnixFileOperations(), checkpoint)))
            throw Fault.New<IOException>(FileSystemMsg.ReviewedOutputDirectoryChangedReviewSaveText);
        uint user = UnixArchiveNative.RequireOrdinaryIdentity();
        using var parent = UnixArchiveNative.PinDirectory(parentPath);
        UnixArchiveNative.RequireCreationDirectory(parent, user);
        if (!JournalRecovery.IsLocalExt4(parentPath, parent))
            throw Fault.New<IOException>(FileSystemMsg.SavingThisOutputRequiresLocalLinuxText);
        var original = UnixFiles.Stat(parent) is { IsDirectory: true } facts ? facts.Identity
            : throw Fault.New<IOException>(FileSystemMsg.OutputDirectoryHasNoStableNativeText);
        ulong mount = UnixFiles.LinuxMountId(parent)
            ?? throw Fault.New<IOException>(FileSystemMsg.OutputDirectoryHasNoLinuxMountText);
        if (approved is not null && (approved.ExistingAncestor != parentPath ||
            approved.Identity != original.ToString() || approved.MountId != mount))
            throw Fault.New<IOException>(FileSystemMsg.ReviewedOutputDirectoryChangedReviewSaveText);

        void VerifyParent()
        {
            cancellation.ThrowIfCancellationRequested();
            checkpoint();
            using var named = UnixArchiveNative.PinDirectory(parentPath);
            UnixArchiveNative.RequireCreationDirectory(named, user);
            if (UnixFiles.Stat(parent)?.Identity != original || UnixFiles.Stat(named)?.Identity != original ||
                UnixFiles.LinuxMountId(parent) != mount || UnixFiles.LinuxMountId(named) != mount)
                throw Fault.New<IOException>(FileSystemMsg.SelectedOutputDirectoryChangedDuringSaveText);
        }

        VerifyParent();
        int parentFd = UnixArchiveNative.Fd(parent);
        // O_TMPFILE is __O_TMPFILE with this architecture's O_DIRECTORY (I656: ARM64 differs from x64).
        int fd = OpenAt(parentFd, ".", 0x400000 | LinuxOpenFlags.Current.Directory | 2 /* O_RDWR */ |
            LinuxOpenFlags.CloseOnExec, 0x180 /* 0600 */);
        if (fd < 0)
            throw Fault.Attach(new IOException(FileSystemMsg.ThisDirectoryCannotHoldUnnamedOutput, Marshal.GetLastPInvokeError()), FileSystemMsg.ThisDirectoryCannotHoldUnnamedOutputText);
        using var stage = new SafeFileHandle((nint)fd, ownsHandle: true);
        if (UnixFiles.Stat(stage) is not { IsRegular: true, LinkCount: 0, Owner: var owner } || owner != user ||
            UnixFiles.LinuxMountId(stage) != mount)
            throw Fault.New<IOException>(FileSystemMsg.UnnamedOutputStageCouldNotIdentifiedText);

        write(stage);
        UnixArchiveNative.SyncFile(stage);
        beforePublish?.Invoke();
        VerifyParent();
        if (LinkAt(UnixArchiveNative.Fd(stage), "", parentFd, leaf, 0x1000 /* AT_EMPTY_PATH */) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            throw error == 17 /* EEXIST */
                ? Fault.Attach(new IOException(FileSystemMsg.FileAlreadyOccupiesSelectedOutputName, error), FileSystemMsg.FileAlreadyOccupiesSelectedOutputNameText)
                : Fault.Attach(new IOException(FileSystemMsg.OutputCouldNotClaimSelectedName, error), FileSystemMsg.OutputCouldNotClaimSelectedNameText);
        }
        published();
        if (UnixFiles.StatChild(parent, leaf)?.Identity != UnixFiles.Stat(stage)?.Identity)
            throw Fault.New<IOException>(FileSystemMsg.PublishedOutputNameChangedInspectDestinationText);
        UnixArchiveNative.SyncDirectory(parent);
        VerifyParent();
        if (UnixFiles.StatChild(parent, leaf)?.Identity != UnixFiles.Stat(stage)?.Identity)
            throw Fault.New<IOException>(FileSystemMsg.PublishedOutputChangedInspectDestinationBeforeText);
    }

    [LibraryImport("libc", EntryPoint = "openat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenAt(int directory, string leaf, int flags, uint mode);

    [LibraryImport("libc", EntryPoint = "linkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int LinkAt(int oldDirectory, string oldPath, int newDirectory, string newPath, int flags);
}
