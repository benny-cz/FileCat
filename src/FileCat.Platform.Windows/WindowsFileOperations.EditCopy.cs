using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Edit;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations : IEditCopyPublisher
{
    IDisposable? IEditCopyPublisher.HoldClearEditInput(SafeFileHandle source, LocalizedText refusal) => HoldClearFileInput(source, refusal);

    internal static WindowsFileTransaction? HoldClearFileInput(SafeFileHandle source, LocalizedText refusal)
    {
        ArchiveOuterEfs.RequireClear(source, refusal);
        try { return WindowsFileTransaction.PinSource(source, refusal); }
        catch (Win32Exception error)
        {
            ArchiveOuterEfs.RequireClear(source, refusal);
            const int SharingViolation = 32, TransactionalConflict = 6800;
            if (error.NativeErrorCode is SharingViolation or TransactionalConflict)
                throw Fault.New<IOException>(WindowsMsg.InputBusySoFileCatCouldNotText, error);
            throw Fault.New<IOException>(Fmt.Sentences(WindowsMsg.EditInputStateNotHeldText, ErrorText.ForPeople(error)), error);
        }
    }

    ISealedEditSnapshot? IEditCopyPublisher.SealSnapshot(EditDirectoryLease directory, string leaf, FileStream writer, CancellationToken ct)
    {
        var refusal = ArchiveOuterEfs.EditTemporaryOutputUnavailable;
        ArchiveOuterEfs.RequireClear(writer.SafeFileHandle, refusal);
        if (!WindowsFileTransaction.CanEncrypt(writer.SafeFileHandle)) return null;

        string identity = directory.Identify(writer.SafeFileHandle);
        // Keep the actual file alive across the writer close. TxF cannot open an ordinary file with a live writer.
        using var anchor = directory.OpenSharedRecord(leaf, ct);
        if (directory.Identify(anchor.SafeFileHandle) != identity) throw ChangedSnapshot();
        writer.Dispose();
        ct.ThrowIfCancellationRequested();

        WindowsFileTransaction? transaction = null;
        FileStream? payload = null;
        try
        {
            transaction = new WindowsFileTransaction("FileCat retained edit snapshot");
            SafeFileHandle handle = transaction.OpenHeldChild(directory.Handle, leaf, GenericRead | Delete | Synchronize);
            try { payload = new FileStream(handle, FileAccess.Read); }
            catch { handle.Dispose(); throw; }
            ArchiveOuterEfs.RequireClear(payload.SafeFileHandle, refusal);
            if (directory.Identify(payload.SafeFileHandle) != identity) throw ChangedSnapshot();
            return new SealedWindowsEditSnapshot(directory, leaf, payload, transaction);
        }
        catch (Exception error)
        {
            try { payload?.Dispose(); } finally { transaction?.Dispose(); }
            ArchiveOuterEfs.RequireClear(anchor.SafeFileHandle, refusal);
            if (error is Win32Exception) throw Fault.New<IOException>(Fmt.Sentences(WindowsMsg.EditSnapshotStateNotHeldText, ErrorText.ForPeople(error)), error);
            throw;
        }

        static IOException ChangedSnapshot() => Fault.New<IOException>(WindowsMsg.PrivateSnapshotChangedWhileFileCatSealedText);
    }

    private sealed class SealedWindowsEditSnapshot(EditDirectoryLease directory, string leaf, FileStream payload,
        WindowsFileTransaction transaction) : ISealedEditSnapshot
    {
        public FileStream Payload => payload;

        public void Retire(ArchiveFileObservation expected, CancellationToken ct)
        {
            directory.ReviewRemoval(payload, leaf, expected, ct);
            ct.ThrowIfCancellationRequested();
            try
            {
                WindowsFileTransaction.RemoveOnClose(payload.SafeFileHandle);
                payload.Dispose();
                transaction.Commit(WindowsMsg.WindowsCouldNotConfirmRemovalPrivateText);
            }
            catch (Win32Exception error)
            {
                throw Fault.New<IOException>(WindowsMsg.PrivateEditSnapshotCouldNotRemovedText(PathValue.Local(directory.Path)), error);
            }
        }

        public void Dispose()
        {
            try { payload.Dispose(); } finally { transaction.Dispose(); }
        }
    }

    LocalizedText? IEditCopyPublisher.PublishEditCopy(SafeFileHandle capture, string sha256, long length, string destination,
        Action checkpoint, bool replaceExisting) =>
        PublishEditCopyCore(capture, sha256, length, destination, checkpoint, beforeCommit: null, replaceExisting);

    internal LocalizedText? PublishEditCopyCore(SafeFileHandle capture, string sha256, long length, string destination,
        Action checkpoint, Action? beforeCommit, bool replaceExisting = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        string target = Path.GetFullPath(destination);
        string folder = Path.GetDirectoryName(target) ?? throw Fault.New<IOException>(WindowsMsg.ChooseDestinationWithContainingFolderText);
        string name = Path.GetFileName(target);
        EditSaveCopyNames.Validate(name);
        bool commitStarted = false;
        try
        {
            checkpoint();
            CheckEditCapture(capture);
            WindowsArchiveNative.Regular(capture, length, artifact: false, mayRename: false);
            using var heldSource = HoldClearFileInput(capture, ArchiveOuterEfs.EditSnapshotUnavailable);
            CheckEditCapture(capture);

            using var local = LocalIconFileLease.TryOpenPlainDirectory(folder);
            var advertised = local is null ? GetVolumeInfo(folder) : null;
            using var network = local is null && advertised?.IsRemote == true ? OpenEditCopyNetworkFolder(folder) : null;
            var directory = local?.LastHandle ?? network ?? throw Fault.New<IOException>(WindowsMsg.SavedCopysDestinationFolderCannotHeldText);
            RequireOrdinaryEditCopyFolder(directory);

            var localVolume = local is null ? null : WindowsArchiveNative.Volume(directory, requirePrivateNtfs: false);
            using var tx = replaceExisting && localVolume is not null && SupportsLocalNtfsTransactions(localVolume)
                ? new WindowsFileTransaction("FileCat save edit copy") : null;
            uint outputFlags = localVolume?.Flags ?? WindowsFileTransaction.VolumeFlags(directory);
            bool canEncrypt = (outputFlags & 0x00020000 /* FILE_SUPPORTS_ENCRYPTION */) != 0;
            if (!replaceExisting && EditCopyDestinationOccupied(directory, name))
                throw EditSaveRefusal.NewNameNeeded();
            using var original = replaceExisting
                ? OpenReviewedEditDestination(directory, name, tx, canReplaceWithoutTransaction: localVolume is not null && !canEncrypt)
                : null;

            if (replaceExisting && tx is null && canEncrypt)
                throw Fault.New<IOException>(WindowsMsg.FileCatCannotHoldSavedCopysEfsText);

            const uint namedStreams = 0x00040000;
            bool inputHasStreams = (WindowsFileTransaction.VolumeFlags(capture) & namedStreams) != 0;
            bool outputHasStreams = (outputFlags & namedStreams) != 0;
            var mark = inputHasStreams ? ReadHeldFileOrigin(capture, CheckEditCapture)
                : ArchiveOriginSnapshot.Absent(ArchiveOriginFormat.WindowsZoneIdentifier);
            bool marked = mark.State == ArchiveOriginState.Present;
            bool markKept = !marked || outputHasStreams;
            long modified = GetBasic(capture).LastWriteTime;
            // l10n: technical (the name of a temporary file)
            string stage = $".filecat-edit-copy-{Guid.NewGuid():N}.tmp";
            string? transactedPath = tx is null ? null : Path.Combine(WindowsFileTransaction.HeldPath(directory), stage);
            FileIdentity savedIdentity;
            const uint writeAccess = GenericRead | GenericWrite | Delete | Synchronize;
            using (var output = tx is null
                ? OpenOrThrow(directory, stage, writeAccess, ShareRead, Create, NonDirectoryFile | OpenReparsePoint,
                    WindowsMsg.CreateTemporarySavedEditText, (uint)FileAttributes.Normal)
                : tx.CreateFile(transactedPath!, writeAccess, ShareRead, WindowsMsg.CreatePrivateSavedEditText))
            {
                bool renamed = false;
                try
                {
                    CheckEditCopyOutput(output);
                    if (transactedPath is not null && !string.Equals(WindowsFileTransaction.HeldPath(output), transactedPath, StringComparison.Ordinal))
                        throw Fault.New<IOException>(WindowsMsg.TemporarySavedEditOpenedOutsideItsText);
                    RequireOrdinaryEditCopyFolder(directory);
                    savedIdentity = EditCopyIdentity(output, tx);
                    CopyCapturedEdit(capture, output, sha256, length, checkpoint);
                    if (marked && outputHasStreams) WriteEditCopyMark(output, tx, transactedPath, mark);
                    if (inputHasStreams && ReadHeldFileOrigin(capture, CheckEditCapture).Digest != mark.Digest)
                        throw Fault.New<IOException>(WindowsMsg.RetainedEditsDownloadMarkChangedDuringText);
                    SetBasic(output, new BasicInfo { LastWriteTime = modified });
                    CheckEditCopyOutput(output);
                    WindowsArchiveNative.Flush(output);
                    if (!DigestMatches(output, sha256, length, CancellationToken.None, () => { checkpoint(); CheckEditCopyOutput(output); }))
                        throw Fault.New<IOException>(WindowsMsg.TemporarySavedEditDoesNotMatchText);
                    checkpoint();
                    RequireOrdinaryEditCopyFolder(directory);
                    CheckEditCopyOutput(output);
                    bool replace = original is not null;
                    if (replace)
                    {
                        RequireReviewedEditDestination(directory, name, original!, tx);
                        if (tx is not null)
                        {
                            NtFile.Rename(original!, directory, $".filecat-edit-copy-{Guid.NewGuid():N}.old", replace: false);
                            WindowsFileTransaction.RemoveOnClose(original!);
                        }
                        original!.Dispose();
                    }
                    // Without a transaction, a leaf name renames within the held destination folder, so a UNC
                    // folder works and no path is resolved again; without replace the rename is atomic no-replace.
                    try { NtFile.Rename(output, tx is null ? null : directory, name, replace: tx is null && replace); }
                    catch (Exception error) when (!replaceExisting && error is IOException or Win32Exception)
                    {
                        if (EditCopyDestinationOccupied(directory, name))
                            throw EditSaveRefusal.NewNameNeeded(error);
                        throw;
                    }
                    renamed = true;
                    commitStarted = tx is null;
                    // FAT can change the ID when the directory entry changes. Query the renamed open item.
                    if (tx is null) savedIdentity = EditCopyIdentity(output, tx);
                }
                finally
                {
                    if (!renamed && tx is null)
                    {
                        try { CheckEditCopyOutput(output); DeleteOpen(output); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
                        { Core.Diagnostics.AppLog.Warn($"FileCat kept the temporary saved edit at {Core.Diagnostics.AppLog.P(Path.Combine(folder, stage))}: {Fault.English(error)}"); }
                    }
                }
            }
            beforeCommit?.Invoke();
            if (tx is not null)
            {
                checkpoint();
                commitStarted = true;
                tx.Commit(WindowsMsg.WindowsCouldNotConfirmPublicationSavedText);
            }
            else WriteThrough(folder);
            using var saved = OpenOrThrow(directory, name, GenericRead | Synchronize, ShareRead, Open,
                NonDirectoryFile | OpenReparsePoint, WindowsMsg.VerifySavedEditText);
            CheckEditCopyOutput(saved);
            if (EditCopyIdentity(saved, tx) != savedIdentity || RandomAccess.GetLength(saved) != length)
                throw Fault.New<IOException>(WindowsMsg.SavedEditsIdentityLengthChangedDuringText);
            if (outputHasStreams && ReadHeldFileOrigin(saved, CheckEditCopyOutput).Digest != mark.Digest)
                throw Fault.New<IOException>(WindowsMsg.SavedEditsDownloadMarkChangedDuringText);
            return markKept ? null : EditSessionStore.DownloadMarkNotKept;
        }
        catch (Exception error) when (commitStarted && error is IOException or UnauthorizedAccessException or Win32Exception)
        { throw Fault.New<IOException>(Fmt.Sentences(WindowsMsg.FinalSavedCopyNotConfirmedText, ErrorText.ForPeople(error)), error); }
        catch (Win32Exception error)
        { throw Fault.New<IOException>(ErrorText.ForPeople(error), error); }
    }

    private static bool EditCopyDestinationOccupied(SafeFileHandle directory, string name)
    {
        int status = TryOpen(directory, name, ReadAttributes | Synchronize, ShareAll, Open, OpenReparsePoint, out var existing);
        using (existing)
        {
            if (status == NameNotFound) return false;
            if (status < 0) throw Error(status, WindowsMsg.ReviewSavedCopysDestinationText);
            return true;
        }
    }

    private static SafeFileHandle OpenEditCopyNetworkFolder(string path)
    {
        var file = CreateFileForIdentity(Long(path), Traverse | ReadAttributes | Synchronize, ShareRead | ShareWrite, 0,
            3 /* OPEN_EXISTING */, 0x02000000 /* BACKUP_SEMANTICS */ | OpenReparsePoint, 0);
        if (!file.IsInvalid) return file;
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        file.Dispose();
        throw error;
    }

    private static void RequireOrdinaryEditCopyFolder(SafeFileHandle directory)
    {
        var attributes = GetBasic(directory).FileAttributes;
        ArchiveOuterEfs.RequireClear((FileAttributes)attributes, ArchiveOuterEfs.EditTemporaryOutputUnavailable);
        if (!IsDirectory(attributes) || IsReparsePoint(attributes))
            throw Fault.New<IOException>(WindowsMsg.SavedCopysDestinationFolderChangedReparseText);
    }

    private static SafeFileHandle? OpenReviewedEditDestination(SafeFileHandle directory, string name,
        WindowsFileTransaction? tx, bool canReplaceWithoutTransaction)
    {
        int status = TryOpen(directory, name, ReadAttributes | Synchronize, ShareAll, Open, OpenReparsePoint, out var reviewed);
        using (reviewed)
        {
            if (status == NameNotFound) return null;
            if (status < 0) throw Error(status, WindowsMsg.ReviewSavedCopysDestinationText);
            ArchiveOuterEfs.RequireClear(reviewed, EfsReplacementUnavailable);
            WindowsArchiveNative.Regular(reviewed, long.MaxValue, artifact: false, mayRename: true);
            if (tx is null && !canReplaceWithoutTransaction)
                throw Fault.New<IOException>(WindowsMsg.FileCatCannotSafelyReplaceExistingSavedText);

            var actual = tx is null
                ? OpenOrThrow(directory, name, ReadAttributes | Synchronize, ShareAll, Open, NonDirectoryFile | OpenReparsePoint,
                    WindowsMsg.HoldExistingSavedCopyDestinationText)
                : tx.OpenHeldChild(directory, name, GenericRead | GenericWrite | Delete | Synchronize);
            try
            {
                ArchiveOuterEfs.RequireClear(actual, EfsReplacementUnavailable);
                if (EditCopyIdentity(actual, tx) != EditCopyIdentity(reviewed, tx))
                    throw Fault.New<IOException>(WindowsMsg.SavedCopysDestinationChangedDuringReviewText);
                return actual;
            }
            catch { actual.Dispose(); throw; }
        }
    }

    private static void RequireReviewedEditDestination(SafeFileHandle directory, string name, SafeFileHandle reviewed,
        WindowsFileTransaction? tx)
    {
        using var named = OpenOrThrow(directory, name, ReadAttributes | Synchronize, ShareAll, Open,
            NonDirectoryFile | OpenReparsePoint, WindowsMsg.CheckReviewedSavedCopyDestinationText);
        ArchiveOuterEfs.RequireClear(named, EfsReplacementUnavailable);
        if (EditCopyIdentity(named, tx) != EditCopyIdentity(reviewed, tx))
            throw Fault.New<IOException>(WindowsMsg.SavedCopysDestinationChangedDuringPreparationText);
    }

    private static FileIdentity EditCopyIdentity(SafeFileHandle file, WindowsFileTransaction? tx)
    {
        try { return ProtectedHexFile.Identity(file); }
        catch (Win32Exception error) when (tx is null && error.NativeErrorCode is 1 or 50 or 87)
        {
            // Some FAT and SMB providers expose only the legacy file index. Compare current live objects only.
            if (!GetEditCopyFileInformation(file, out var information))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            if ((information.IndexHigh | information.IndexLow) == 0)
                throw Fault.New<IOException>(WindowsMsg.DestinationDoesNotProvideUsableSavedText);
            return new(information.VolumeSerial, $"{information.IndexHigh:X8}{information.IndexLow:X8}");
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EditCopyFileInformation
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint VolumeSerial, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetEditCopyFileInformation(SafeFileHandle file, out EditCopyFileInformation information);

    private static void CheckEditCapture(SafeFileHandle file) => ArchiveOuterEfs.RequireClear(file, ArchiveOuterEfs.EditSnapshotUnavailable);
    private static void CheckEditCopyOutput(SafeFileHandle file) => ArchiveOuterEfs.RequireClear(file, ArchiveOuterEfs.EditTemporaryOutputUnavailable);

    private static void CopyCapturedEdit(SafeFileHandle source, SafeFileHandle output, string expectedSha256, long length, Action checkpoint)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[(int)Math.Min(1024 * 1024, length)];
        for (long offset = 0; offset < length;)
        {
            checkpoint(); CheckEditCapture(source);
            int count = RandomAccess.Read(source, buffer.AsSpan(0, (int)Math.Min(length - offset, buffer.Length)), offset);
            CheckEditCapture(source);
            if (count == 0) throw Fault.New<IOException>(WindowsMsg.RetainedEditEndedBeforeItsCapturedText);
            CheckEditCopyOutput(output);
            RandomAccess.Write(output, buffer.AsSpan(0, count), offset);
            hash.AppendData(buffer.AsSpan(0, count));
            offset += count;
        }
        CheckEditCapture(source);
        if (RandomAccess.GetLength(source) != length || Convert.ToHexString(hash.GetHashAndReset()) != expectedSha256)
            throw Fault.New<IOException>(WindowsMsg.RetainedEditNoLongerMatchesCapturedText);
    }

    private static void WriteEditCopyMark(SafeFileHandle output, WindowsFileTransaction? tx, string? path, ArchiveOriginSnapshot mark)
    {
        CheckEditCopyOutput(output);
        const uint access = GenericRead | GenericWrite | Synchronize, share = ShareRead | ShareDelete;
        using var zone = tx is null
            ? OpenOrThrow(output, ZoneStream, access, share, Create, NonDirectoryFile | OpenReparsePoint, WindowsMsg.SaveEditsDownloadMarkText)
            : tx.CreateFile(path! + ZoneStream, access, share, WindowsMsg.SaveEditsDownloadMarkText);
        if (ProtectedHexFile.Identity(zone) != ProtectedHexFile.Identity(output))
            throw Fault.New<IOException>(WindowsMsg.SavedEditsDownloadMarkBelongsToText);
        CheckEditCopyOutput(zone);
        RandomAccess.Write(zone, mark.Bytes, 0);
        WindowsArchiveNative.Flush(zone);
        if (ReadHeldFileOrigin(output, zone, CheckEditCopyOutput).Digest != mark.Digest)
            throw Fault.New<IOException>(WindowsMsg.SavedEditsDownloadMarkCouldNotText);
    }
}
