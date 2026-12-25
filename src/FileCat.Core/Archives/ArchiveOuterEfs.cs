using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Archives;

internal static class ArchiveOuterEfs
{
    internal static LocalizedText UpdateUnavailable => ArchivesMsg.UpdateUnavailableText;
    internal static LocalizedText UpdateStageUnavailable => ArchivesMsg.UpdateStageUnavailableText;
    internal static LocalizedText UpdateOutputUnavailable => ArchivesMsg.UpdateOutputUnavailableText;
    internal static LocalizedText NativeUpdateArtifactUnavailable => ArchivesMsg.NativeUpdateArtifactUnavailableText;
    internal static LocalizedText NativeUpdateOutputUnavailable => ArchivesMsg.NativeUpdateOutputUnavailableText;
    internal static LocalizedText EditUnavailable => ArchivesMsg.EditUnavailableText;
    internal static LocalizedText WorkingCopyUnavailable => ArchivesMsg.WorkingCopyUnavailableText;
    internal static LocalizedText EditTemporaryOutputUnavailable => ArchivesMsg.EditTemporaryOutputUnavailableText;
    internal static LocalizedText EditSnapshotUnavailable => ArchivesMsg.EditSnapshotUnavailableText;
    internal static LocalizedText PackUnavailable => ArchivesMsg.PackUnavailableText;
    internal static LocalizedText SpoolUnavailable => ArchivesMsg.SpoolUnavailableText;
    internal static LocalizedText SpoolUnknown => ArchivesMsg.SpoolUnknownText;

    internal static LocalizedText OutputUnavailable(ContentOutputKind method) => method switch
    {
        ContentOutputKind.Extraction => ArchivesMsg.ExtractionOutputUnavailableText,
        ContentOutputKind.Drag => ArchivesMsg.DragOutputUnavailableText,
        ContentOutputKind.RemoteUpload => ArchivesMsg.UploadOutputUnavailableText,
        ContentOutputKind.EditSession => EditUnavailable,
        _ => SpoolUnavailable,
    };

    private static LocalizedText OutputUnknown(ContentOutputKind method) => method == ContentOutputKind.DiskCache
        ? SpoolUnknown
        : ArchivesMsg.OutputProtectionUnknownText;

    internal static void RequireClearOutput(OutputEfsObservation protection, ContentOutputKind method) =>
        RequireClearOutput(protection.Status, method);

    internal static void RequireClearOutput(OutputEfsObservation.State protection, ContentOutputKind method)
    {
        switch (protection)
        {
            case OutputEfsObservation.State.Encrypted:
                throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, OutputUnavailable(method)) { IsEfsRefusal = true };
            case OutputEfsObservation.State.Unknown:
                throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, OutputUnknown(method));
        }
    }

    internal static void RequireClear(SafeFileHandle source, LocalizedText? reason = null)
    {
        if (OperatingSystem.IsWindows()) RequireClear(File.GetAttributes(source), reason ?? UpdateUnavailable);
    }

    internal static void RequireClear(FileAttributes attributes, LocalizedText reason)
    {
        if ((attributes & FileAttributes.Encrypted) != 0)
            throw new ArchiveWriteException(ArchiveWriteReason.PublicationUnavailable, reason) { IsEfsRefusal = true };
    }
}
