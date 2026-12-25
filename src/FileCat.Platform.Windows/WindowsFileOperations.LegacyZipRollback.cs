using System.ComponentModel;
using System.Text;
using FileCat.Core.Archives;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations
{
    LegacyZipRollbackResult ILegacyZipBackupRestorer.RollbackLegacyZip(string archive, string backup, string stage,
        LegacyZipRollbackFile published, LegacyZipRollbackFile original) =>
        RollbackLegacyZipCore(archive, backup, stage, published, original, afterRetire: null);

    internal static LegacyZipRollbackResult RollbackLegacyZipCore(string archive, string backup, string stage,
        LegacyZipRollbackFile published, LegacyZipRollbackFile original, Action? afterRetire)
    {
        string folder = Path.GetDirectoryName(archive)!;
        if (folder != Path.GetDirectoryName(backup) || folder != Path.GetDirectoryName(stage) ||
            published.Encrypted || published.Version.Identity == original.Version.Identity)
            return new(false, false, WindowsMsg.LegacyZipRollbackDoesNotHaveText);
        using var parent = LocalIconFileLease.TryOpenPlainDirectory(folder);
        if (parent is null) return new(false, false, WindowsMsg.LegacyZipFolderCouldNotHeldText);
        string archiveName = Path.GetFileName(archive);
        try
        {
            using var rebuild = OpenLegacyZipRollbackFile(parent.LastHandle, archiveName);
            using var retained = OpenLegacyZipRollbackFile(parent.LastHandle, Path.GetFileName(backup));
            var rebuildMark = VerifyLegacyZipRollbackFile(rebuild, published, allowMissingOrigin: true);
            VerifyLegacyZipRollbackFile(retained, original, allowMissingOrigin: false);
            NtFile.Rename(rebuild, parent.LastHandle, Path.GetFileName(stage), replace: false);
            try
            {
                afterRetire?.Invoke();
                CheckLegacyZipRollbackProtection(retained, original.Encrypted);
                NtFile.Rename(retained, parent.LastHandle, archiveName, replace: false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
            {
                try { NtFile.Rename(rebuild, parent.LastHandle, archiveName, replace: false); }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException or Win32Exception)
                {
                    WriteThrough(folder);
                    return new(false, true, Fmt.Sentences(WindowsMsg.OriginalLostItsNameRebuiltAtTemporaryNameText, ErrorText.ForPeople(error)));
                }
                WriteThrough(folder);
                return new(false, false, Fmt.Sentences(WindowsMsg.OriginalLostItsNameRebuiltAtArchiveNameText, ErrorText.ForPeople(error)));
            }

            rebuild.Dispose();
            bool kept = !TryDiscardLegacyZipRebuild(parent.LastHandle, Path.GetFileName(stage), published, rebuildMark);
            WriteThrough(folder);
            return new(true, kept);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return new(false, false, ErrorText.ForPeople(error));
        }
    }

    private static SafeFileHandle OpenLegacyZipRollbackFile(SafeFileHandle parent, string name, bool allowDelete = true) =>
        OpenOrThrow(parent, name, ReadData | ReadAttributes | Synchronize | (allowDelete ? Delete : 0), ShareRead, Open,
            NonDirectoryFile | OpenReparsePoint, WindowsMsg.OpenHeldZipFileText);

    private static ArchiveOriginSnapshot VerifyLegacyZipRollbackFile(SafeFileHandle file, LegacyZipRollbackFile expected,
        bool allowMissingOrigin, Func<ArchiveOriginSnapshot>? readOrigin = null, Action? checkpoint = null)
    {
        WindowsArchiveNative.Regular(file, expected.Version.Length, artifact: false, mayRename: true);
        if (ProtectedHexFile.Identity(file).ToString() != expected.Version.Identity ||
            !DigestMatches(file, expected.Version.Sha256, expected.Version.Length, CancellationToken.None,
                () =>
                {
                    checkpoint?.Invoke();
                    CheckLegacyZipRollbackProtection(file, expected.Encrypted);
                }))
            throw Fault.New<IOException>(WindowsMsg.ZipObjectsIdentityBytesChangedBeforeText);
        var mark = readOrigin?.Invoke() ?? ReadLegacyZipRollbackOrigin(file, expected.Encrypted);
        RequireZipOrigin(mark, expected.Origin, allowMissingOrigin);
        return mark;
    }

    private static void RequireZipOrigin(ArchiveOriginSnapshot mark, string? expected, bool allowMissingOrigin = false)
    {
        string? text = null;
        if (mark.State == ArchiveOriginState.Present)
        {
            using var reader = new StreamReader(new MemoryStream(mark.Bytes.ToArray(), writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        if ((!allowMissingOrigin || text is not null) && !string.Equals(text, expected, StringComparison.Ordinal))
            throw Fault.New<IOException>(WindowsMsg.ZipObjectsDownloadMarkChangedBeforeText);
    }

    private static ArchiveOriginSnapshot ReadLegacyZipRollbackOrigin(SafeFileHandle file, bool encrypted) =>
        ReadHeldFileOrigin(file, held => CheckLegacyZipRollbackProtection(held, encrypted));

    private static ArchiveOriginSnapshot ReadHeldFileOrigin(SafeFileHandle file, Action<SafeFileHandle> checkProtection)
    {
        checkProtection(file);
        const ArchiveOriginFormat format = ArchiveOriginFormat.WindowsZoneIdentifier;
        int status = TryOpen(file, ZoneStream, GenericRead | Synchronize, ShareRead | ShareDelete, Open, NonDirectoryFile, out var zone);
        using (zone)
        {
            if (status == NameNotFound)
            {
                checkProtection(file);
                return ArchiveOriginSnapshot.Absent(format);
            }
            if (status < 0) throw Error(status, WindowsMsg.OpenHeldDownloadMarkText);
            return ReadHeldFileOrigin(file, zone, checkProtection);
        }
    }

    private static ArchiveOriginSnapshot ReadHeldFileOrigin(SafeFileHandle file, SafeFileHandle zone, Action<SafeFileHandle> checkProtection)
    {
        if (ProtectedHexFile.Identity(zone) != ProtectedHexFile.Identity(file))
            throw Fault.New<IOException>(WindowsMsg.DownloadMarkDoesNotBelongToHeldText);
        long size = RandomAccess.GetLength(zone);
        if (size < 0 || size > MaxOriginMarkBytes) throw Fault.New<IOException>(WindowsMsg.DownloadMarkExceedsInspectionLimitText);
        var bytes = new byte[(int)size];
        int offset = 0;
        while (offset < bytes.Length)
        {
            checkProtection(file);
            checkProtection(zone);
            int count = RandomAccess.Read(zone, bytes.AsSpan(offset), offset);
            if (count == 0) throw Fault.New<IOException>(WindowsMsg.DownloadMarkChangedDuringReviewText);
            offset += count;
        }
        checkProtection(file);
        checkProtection(zone);
        if (RandomAccess.GetLength(zone) != size) throw Fault.New<IOException>(WindowsMsg.DownloadMarkChangedDuringReviewText);
        return ArchiveOriginSnapshot.Present(ArchiveOriginFormat.WindowsZoneIdentifier, bytes);
    }

    private static void CheckLegacyZipRollbackProtection(SafeFileHandle file, bool encrypted)
    {
        var attributes = (FileAttributes)GetBasic(file).FileAttributes;
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            attributes.HasFlag(FileAttributes.Encrypted) != encrypted)
            throw Fault.New<IOException>(WindowsMsg.HeldZipObjectsProtectionChangedBeforeText);
    }
}
