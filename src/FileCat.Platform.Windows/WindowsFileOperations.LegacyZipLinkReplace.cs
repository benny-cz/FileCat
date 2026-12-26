using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.HiddenData;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations
{
    private const FileAttributes ZipLinkAttributes = FileAttributes.Normal | FileAttributes.Archive | FileAttributes.Hidden |
        FileAttributes.NotContentIndexed | FileAttributes.System;
    private const uint ZipLinkFileOptions = NonDirectoryFile | OpenReparsePoint;

    private static LegacyZipInPlaceResult? PublishLegacyZipLinkReplacement(SafeFileHandle directory, string archive, string stage, string backup,
        LegacyZipRollbackFile original, SafeFileHandle originalPin, LegacyZipRollbackFile rebuilt, SafeFileHandle stagePin,
        Action checkpoint, Action? beforeCommit, Action? afterCommit)
    {
        bool prepared = false, commitAttempted = false;
        try
        {
            using var transaction = new WindowsFileTransaction("FileCat hard-linked ZIP publication");
            using var source = transaction.OpenHeldChild(directory, archive, GenericRead | Delete | Synchronize);
            RequireZipLinkIdentity(source, originalPin);
            uint links = WindowsArchiveNative.Regular(source, original.Version.Length, artifact: false, mayRename: true);
            if (links < 2 || !OrdinaryZipLinkFile(source) || !HasNoZipObjectId(source) ||
                !WindowsArchiveNative.HasNoDistinctShortName(source, archive)) return null;
            var originalMark = VerifyTransactedPublicationInput(source, transaction, original, checkpoint);
            var metadata = GetBasic(source);
            byte[] security = WindowsArchiveNative.ReadOuterSecurity(source);
            var descriptor = new RawSecurityDescriptor(security, 0);
            const ControlFlags excluded = ControlFlags.SystemAclPresent | ControlFlags.SystemAclProtected |
                ControlFlags.DiscretionaryAclProtected;
            if ((descriptor.ControlFlags & excluded) != 0) return null;

            // The transacted source holds its exact selected name against writers, EFS and removal.
            // NTFS returns EAs through the ordinary handles, which remain bound to the same objects.
            using var sourceMetadata = OpenOrThrow(directory, archive, GenericRead | Synchronize, ShareAll, Open, ZipLinkFileOptions, WindowsMsg.ReadOriginalZipExtendedAttributesText);
            RequireZipLinkIdentity(sourceMetadata, source);
            byte[]? eas = WindowsHiddenData.ReadArchiveCopyEas(sourceMetadata);
            if (eas is null) return null;
            var inventory = WindowsHiddenData.ReadStreamInventory(source, CancellationToken.None);
            if (inventory.State != HiddenInventoryState.Complete || inventory.Items.Any(item => item.Role is not (HiddenMetadataRole.Ordinary or HiddenMetadataRole.DownloadMark)))
                return null;
            string sourceName = WindowsFileTransaction.HeldPath(source);
            if (originalMark.State == ArchiveOriginState.Present)
            {
                using var zone = transaction.OpenExisting(sourceName + ZoneStream, GenericRead | Synchronize, ShareRead | ShareDelete, WindowsMsg.InspectHeldZipDownloadMarkText);
                RequireZipLinkIdentity(zone, source);
                if (!OrdinaryZipLinkFile(zone)) return null;
            }
            var streams = new List<ZipLinkStream>();
            foreach (var item in inventory.Items.Where(item => item.Role != HiddenMetadataRole.DownloadMark))
            {
                checkpoint();
                // l10n: technical (the notation of a stream's name)
                string name = ":" + item.Name + ":$DATA";
                using var input = transaction.OpenExisting(sourceName + name, GenericRead | Synchronize, ShareRead | ShareDelete, WindowsMsg.InspectHeldZipStreamText);
                RequireZipLinkIdentity(input, source);
                if (!OrdinaryZipLinkFile(input) || RandomAccess.GetLength(input) != item.Size) return null;
                streams.Add(new(name, item.Size, DigestZipLinkStream(input, item.Size, checkpoint)));
            }

            using var stageMetadata = OpenOrThrow(directory, stage, GenericRead | Synchronize, ShareAll, Open, ZipLinkFileOptions, WindowsMsg.HoldRebuildMetadataThroughPublicationText);
            RequireZipLinkIdentity(stageMetadata, stagePin);
            ArchiveOriginSnapshot publishedMark;
            using (var working = OpenOrThrow(directory, stage, GenericRead | GenericWrite | Synchronize, ShareRead, Open, ZipLinkFileOptions,
                WindowsMsg.PrepareVerifiedZipRebuildNamespaceReplacementText))
            {
                RequireZipLinkIdentity(working, stagePin);
                WindowsArchiveNative.Regular(working, rebuilt.Version.Length, artifact: true, mayRename: true);
                if (!OrdinaryZipLinkFile(working) || !HasNoZipObjectId(working) || !WindowsArchiveNative.HasNoExtendedAttributes(working) ||
                    !WindowsArchiveNative.ReadOuterSecurity(working).AsSpan().SequenceEqual(security)) return null;
                var rebuiltMark = VerifyLegacyZipRollbackFile(working, rebuilt, allowMissingOrigin: false, checkpoint: checkpoint);
                WindowsArchiveNative.RequireSnapshotStreams(working, rebuilt.Version.Length, rebuiltMark);
                publishedMark = string.Equals(original.Origin, rebuilt.Origin, StringComparison.Ordinal) ? originalMark : rebuiltMark;
                prepared = true;
                if (publishedMark.Digest != rebuiltMark.Digest)
                {
                    using var zone = OpenOrThrow(working, ZoneStream, GenericWrite | ReadAttributes | Synchronize, ShareAll, Open, ZipLinkFileOptions,
                        WindowsMsg.KeepExactOriginalZipDownloadMarkText);
                    WriteZipPublicationOrigin(working, zone, publishedMark);
                }
                foreach (var stream in streams)
                {
                    checkpoint();
                    using var input = transaction.OpenExisting(sourceName + stream.Name, GenericRead | Synchronize, ShareRead | ShareDelete, WindowsMsg.OpenHeldZipStreamText);
                    RequireZipLinkIdentity(input, source);
                    CheckLegacyZipRollbackProtection(working, encrypted: false);
                    using var output = OpenOrThrow(working, stream.Name, GenericRead | GenericWrite | Synchronize, ShareAll, Create, ZipLinkFileOptions,
                        WindowsMsg.PreserveStreamHeldZipRebuildText);
                    RequireZipLinkIdentity(output, working);
                    CopyLegacyZipPublicationBytes(input, output, stream.Length, checkpoint);
                    WindowsArchiveNative.Flush(output);
                }
                checkpoint();
                CheckLegacyZipRollbackProtection(working, encrypted: false);
                WindowsHiddenData.WriteArchiveCopyEas(working, eas);
                SetBasic(working, new BasicInfo { CreationTime = metadata.CreationTime, FileAttributes = metadata.FileAttributes });
                WindowsArchiveNative.Flush(working);
            }

            using (var output = transaction.OpenHeldChild(directory, stage, GenericRead | GenericWrite | Delete | Synchronize))
            {
                RequireZipLinkIdentity(output, stagePin);
                VerifyZipLinkMetadata(output, stageMetadata, transaction, rebuilt, publishedMark, metadata, security, eas, streams, checkpoint);
                Rename(source, directory, backup, replace: false);
                Rename(output, directory, archive, replace: false);
                if (!WindowsArchiveNative.HasNoDistinctShortName(output, archive))
                    throw Fault.New<IOException>(WindowsMsg.RebuiltZipAcquiredDifferentShortNameText);
                beforeCommit?.Invoke();
                checkpoint();
            }
            source.Dispose();
            commitAttempted = true;
            transaction.Commit(WindowsMsg.WindowsCouldNotConfirmPublicationHardText);
            afterCommit?.Invoke();

            using var adopted = OpenOrThrow(directory, archive, GenericRead | Synchronize, ShareRead, Open, ZipLinkFileOptions, WindowsMsg.VerifyPublishedZipRebuildText);
            VerifyZipLinkMetadata(adopted, adopted, null, rebuilt, publishedMark, metadata, security, eas, streams, static () => { });
            using var retained = OpenLegacyZipRollbackFile(directory, backup, allowDelete: false);
            VerifyLegacyZipRollbackFile(retained, original, allowMissingOrigin: false);
            if (WindowsArchiveNative.Regular(retained, original.Version.Length, artifact: false, mayRename: true) != links)
                throw Fault.New<IOException>(WindowsMsg.FileCatCouldNotConfirmOriginalZIPsText);
            return new(true, WindowsMsg.FileCatRetainedOriginalZipAtBackupText);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or OperationCanceledException or NotSupportedException)
        {
            LocalizedText? review = commitAttempted ? WindowsMsg.FileCatCouldNotVerifyHardLinkedText
                : prepared ? WindowsMsg.ZipTransactionStoppedBeforeCommitPreparedText : null;
            return new(false, review, error is Win32Exception ? Fault.New<IOException>(ErrorText.ForPeople(error), error) : error);
        }
    }

    private sealed record ZipLinkStream(string Name, long Length, string Sha256);

    private static void VerifyZipLinkMetadata(SafeFileHandle file, SafeFileHandle metadataReader, WindowsFileTransaction? transaction,
        LegacyZipRollbackFile expected, ArchiveOriginSnapshot expectedMark, BasicInfo original, byte[] security, byte[] eas,
        IReadOnlyList<ZipLinkStream> streams, Action checkpoint)
    {
        RequireZipLinkIdentity(metadataReader, file);
        var mark = transaction is null ? VerifyLegacyZipRollbackFile(file, expected, allowMissingOrigin: false, checkpoint: checkpoint)
            : VerifyTransactedPublicationInput(file, transaction, expected, checkpoint);
        if (mark.Digest != expectedMark.Digest || !HasNoZipObjectId(file))
            throw Fault.New<IOException>(WindowsMsg.ExactZipDownloadMarkObjectIdText);
        RequirePreservedLegacyZipMetadata(file, expected.Version.Length, original, security);
        var inventory = WindowsHiddenData.ReadStreamInventory(file, CancellationToken.None);
        if (inventory.State != HiddenInventoryState.Complete || inventory.Items.Length != streams.Count + (mark.State == ArchiveOriginState.Present ? 1 : 0) ||
            WindowsHiddenData.ReadArchiveCopyEas(metadataReader) is not { } actualEas || !actualEas.AsSpan().SequenceEqual(eas))
            throw Fault.New<IOException>(WindowsMsg.ZipRebuildsStreamsExtendedAttributesChangedText);
        foreach (var stream in streams)
        {
            checkpoint();
            using var input = transaction is null
                ? OpenOrThrow(file, stream.Name, GenericRead | Synchronize, ShareAll, Open, ZipLinkFileOptions, WindowsMsg.VerifyPublishedZipStreamText)
                : transaction.OpenExisting(WindowsFileTransaction.HeldPath(file) + stream.Name, GenericRead | Synchronize, ShareAll, WindowsMsg.VerifyTransactedZipStreamText);
            RequireZipLinkIdentity(input, file);
            if (!OrdinaryZipLinkFile(input) || !DigestMatches(input, stream.Sha256, stream.Length, CancellationToken.None, () =>
                {
                    checkpoint();
                    CheckLegacyZipRollbackProtection(file, encrypted: false);
                    CheckLegacyZipRollbackProtection(input, encrypted: false);
                }))
                throw Fault.New<IOException>(WindowsMsg.PreservedZipStreamChangedDuringPublicationText);
        }
    }

    private static void RequireZipLinkIdentity(SafeFileHandle file, SafeFileHandle expected)
    {
        CheckLegacyZipRollbackProtection(file, encrypted: false);
        if (ProtectedHexFile.Identity(file) != ProtectedHexFile.Identity(expected))
            throw Fault.New<IOException>(WindowsMsg.HeldZipFileStreamNoLongerText);
    }

    private static bool OrdinaryZipLinkFile(SafeFileHandle file) =>
        ((FileAttributes)GetBasic(file).FileAttributes & ~ZipLinkAttributes) == 0 && WindowsCompression.Query(file).Native == WindowsCompression.None;

    private static string DigestZipLinkStream(SafeFileHandle file, long length, Action checkpoint)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        for (long offset = 0; offset < length;)
        {
            checkpoint();
            int read = RandomAccess.Read(file, buffer.AsSpan(0, (int)Math.Min(buffer.Length, length - offset)), offset);
            if (read == 0) throw Fault.New<IOException>(WindowsMsg.ReviewedZipStreamChangedLengthText);
            digest.AppendData(buffer.AsSpan(0, read));
            offset += read;
        }
        return Convert.ToHexString(digest.GetHashAndReset());
    }

    private static unsafe bool HasNoZipObjectId(SafeFileHandle file)
    {
        byte* data = stackalloc byte[64];
        return !ReadZipObjectId(file, 0x0009009C /* FSCTL_GET_OBJECT_ID */, 0, 0, data, 64, out _, 0) && Marshal.GetLastPInvokeError() == 2;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool ReadZipObjectId(SafeFileHandle file, uint operation, nint input, uint inputBytes,
        byte* output, uint outputBytes, out uint written, nint overlapped);
}
