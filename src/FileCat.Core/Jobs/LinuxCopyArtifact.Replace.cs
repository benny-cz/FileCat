using System.Runtime.InteropServices;
using FileCat.Core.Archives.Unix;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Jobs;

internal sealed partial class LinuxCopyArtifact
{
    private bool _replacementTouchedNamespace;
    internal bool ReplacementTouchedNamespace => _replacementTouchedNamespace;

    /// <summary>Only the Linux x64/ext4 lane has been exercised for held, no-replace retirement and publication.</summary>
    internal static unsafe bool CanGuardedReplace(DestinationPathReview review, string target,
        IReadOnlyDictionary<string, FileIdentity>? knownFolders)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            Path.GetDirectoryName(target) is not { } parentPath) return false;
        try
        {
            using var parent = PinParent(review, parentPath, knownFolders);
            byte* filesystem = stackalloc byte[256];
            new Span<byte>(filesystem, 256).Clear();
            if (FStatFs(parent, filesystem) != 0 || *(nint*)filesystem != 0xef53 /* EXT4_SUPER_MAGIC */)
                return false;
            string leaf = Path.GetFileName(target);
            return UnixFiles.StatChild(parent, leaf) is { IsRegular: true, LinkCount: 1 } &&
                UnixFiles.LinuxMountIdChild(parent, leaf) == review.MountId;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    /// <summary>
    /// Retire the exact reviewed target without overwriting a name claimed after review, then link the held unnamed
    /// copy at the now-free target. A crash can leave either name, so the recovery name is durable before retirement.
    /// A substitution caught after retirement is restored only with RENAME_NOREPLACE; otherwise both objects are kept.
    /// </summary>
    internal BoundReplacement PublishReplace(string target, FileTreeReview? review, int step, CancellationToken ct,
        Action? beforeRetireForTest = null, Action? afterRetireForTest = null,
        Action? afterPublishForTest = null)
    {
        if (!_anonymous || _file is null || _identity is null || _published ||
            !string.Equals(Path.GetDirectoryName(target), _parentPath, StringComparison.Ordinal))
            return new(false, false, Reason: JobsMsg.HeldIncomingCopyNotReadyGuardedText);
        var prior = review?.FindItem(target);
        if (prior?.Version.Identity is null || prior.Version.MountId is null ||
            prior.Version.Info.IsDirectory || prior.Version.Info.IsLink ||
            prior.Version.MountId != _review.MountId)
            return new(false, false, Reason: JobsMsg.ExistingTargetHasNoUsableReviewedText);
        string targetLeaf = Path.GetFileName(target);
        if (targetLeaf.Length == 0 || targetLeaf is "." or ".." || targetLeaf.Contains('/'))
            return new(false, false, Reason: JobsMsg.ReplacementNameAmbiguousText);
        PathUtil.RefuseAmbiguousUnixName(targetLeaf);
        int parentFd = checked((int)_parent.DangerousGetHandle());
        int oldFd = OpenAt(parentFd, targetLeaf,
            LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec | 0x800 | 0x100, 0);
        if (oldFd < 0)
            return new(false, false, Reason: JobsMsg.ReviewedDestinationCouldNotOpenedWithoutText);
        using var old = new SafeFileHandle(oldFd, ownsHandle: true);
        if (!MatchesOld(old, targetLeaf, prior, ct) || !ParentStillNamed())
            return new(false, false, Reason: JobsMsg.DestinationChangedAfterItsConflictReviewText);
        ct.ThrowIfCancellationRequested();
        // l10n: technical (a file's private name while it is replaced)
        string recoveryLeaf = ".filecat-replaced-" + Guid.NewGuid().ToString("N") + ".bak";
        string recoveryPath = Path.Join(_parentPath, recoveryLeaf);
        _journal.ReplacementRecovery(step, recoveryPath);
        if (!MatchesOld(old, targetLeaf, prior, ct) || !ParentStillNamed())
            return new(false, false, Reason: JobsMsg.DestinationChangedBeforeGuardedRetirementText);
        beforeRetireForTest?.Invoke();
        if (RenameAt2(parentFd, targetLeaf, parentFd, recoveryLeaf, 1 /* RENAME_NOREPLACE */) != 0)
            return new(false, false, Reason: JobsMsg.ReviewedDestinationCouldNotRetiredWithoutText(Marshal.GetLastPInvokeError()));
        _replacementTouchedNamespace = true;
        if (!MatchesOld(old, recoveryLeaf, prior, CancellationToken.None))
            return RestoreOrRetain(targetLeaf, recoveryLeaf, recoveryPath,
                JobsMsg.ObjectRetiredFromTargetNotReviewedText);
        try
        {
            afterRetireForTest?.Invoke();
            PublishNoReplace(target);
            afterPublishForTest?.Invoke();
            if (!MatchesOld(old, recoveryLeaf, prior, CancellationToken.None) || !IsNamedAt(target) || !ParentStillNamed())
            {
                _journal.RequireRecovery();
                return new(false, true, recoveryPath,
                    JobsMsg.CopiedRetiredObjectsNeedReviewAfterText);
            }
            return new(true, true, recoveryPath, JobsMsg.PreviousDestinationRetainedReviewText)
                { KeptByDesign = true, RetainedIdentity = prior.Version.Identity };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_published)
            {
                _journal.RequireRecovery();
                return new(false, true, recoveryPath,
                    JobsMsg.CopyMayHaveReachedItsTargetText(ErrorText.ForPeople(ex)));
            }
            return RestoreOrRetain(targetLeaf, recoveryLeaf, recoveryPath,
                JobsMsg.HeldIncomingCopyCouldNotClaimText(ErrorText.ForPeople(ex)));
        }
    }

    private bool MatchesOld(SafeFileHandle old, string leaf, FileTreeReview.Item prior, CancellationToken ct)
    {
        try
        {
            var version = prior.Version;
            var facts = UnixFiles.Stat(old);
            if (facts is not { IsRegular: true, LinkCount: 1 } actual ||
                actual.Identity.ToString() != version.Identity ||
                actual.Size != version.Info.Size ||
                UnixFiles.LinuxMountId(old) != version.MountId ||
                File.GetLastWriteTimeUtc(old) != version.Info.ModifiedUtc ||
                UnixFiles.StatChild(_parent, leaf)?.Identity != actual.Identity)
                return false;
            if (prior.Content is { } content && HashHeld(old, content.Length, _ => { }, ct) != content.Sha256)
                return false;
            return UnixFiles.Stat(old) is { } after && after.Identity == actual.Identity &&
                after.Size == actual.Size && File.GetLastWriteTimeUtc(old) == version.Info.ModifiedUtc &&
                UnixFiles.StatChild(_parent, leaf)?.Identity == actual.Identity;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private BoundReplacement RestoreOrRetain(string targetLeaf, string recoveryLeaf,
        string recoveryPath, LocalizedText reason)
    {
        int parentFd = checked((int)_parent.DangerousGetHandle());
        // A writer may have substituted the target between the final check and rename. Restore the object that
        // actually moved, never the older reviewed descriptor, and only into a still-free original name.
        var moved = UnixFiles.StatChild(_parent, recoveryLeaf);
        if (ParentStillNamed() && moved is { IsRegular: true } retired &&
            RenameAt2(parentFd, recoveryLeaf, parentFd, targetLeaf, 1 /* RENAME_NOREPLACE */) == 0)
        {
            try
            {
                SyncParent();
                if (UnixFiles.StatChild(_parent, targetLeaf)?.Identity == retired.Identity &&
                    UnixFiles.StatChild(_parent, recoveryLeaf) is null && ParentStillNamed())
                {
                    _journal.RequireRecovery();
                    return new(false, true, Reason: Fmt.Sentences(reason, JobsMsg.RetiredObjectRestoredText));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _journal.RequireRecovery();
        return new(false, true, recoveryPath,
            Fmt.Sentences(reason, JobsMsg.RetiredNameMayHoldFileText));
    }

    private void SyncParent()
    {
        int fd = OpenAt(checked((int)_parent.DangerousGetHandle()), ".",
            LinuxOpenFlags.Current.Directory | LinuxOpenFlags.Current.NoFollow | LinuxOpenFlags.CloseOnExec, 0);
        if (fd < 0) throw Fault.Attach(new IOException(JobsMsg.CopysDestinationDirectoryCannotOpenedSync, Marshal.GetLastPInvokeError()), JobsMsg.CopysDestinationDirectoryCannotOpenedSyncText);
        using var sync = new SafeFileHandle(fd, ownsHandle: true);
        if (UnixFiles.Stat(sync)?.Identity != UnixFiles.Stat(_parent)?.Identity)
            throw Fault.New<IOException>(JobsMsg.CopysDestinationDirectoryChangedBeforeSyncText);
        UnixArchiveNative.SyncDirectory(sync);
    }

    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameAt2(int oldDirectory, string oldName, int newDirectory, string newName, uint flags);

    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static unsafe partial int FStatFs(SafeFileHandle handle, byte* buffer);
}
