using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

/// <summary>Saves a metadata-only report without truncating an unqualified Windows destination.</summary>
internal static class WindowsMetadataReportOutput
{
    private const uint WriteAccess = GenericWrite | ReadAttributes | Synchronize;
    private const uint NoFollowFile = NonDirectoryFile | OpenReparsePoint;
    private const int WriteChunkSize = 64 * 1024;

    internal static LocalizedText? Save(string path, string text, Action directOutputStarted, CancellationToken ct,
        Action? afterCommit = null, Action? beforeCommit = null, bool includeBom = true, bool atomicOutput = false,
        bool allowReplace = true)
    {
        ct.ThrowIfCancellationRequested();
        if (!allowReplace && !atomicOutput)
            throw Fault.Attach(new ArgumentException(Windows2Msg.NoReplaceReportMustUseAtomic, nameof(atomicOutput)), Windows2Msg.NoReplaceReportMustUseAtomicText);
        var contents = Encoding.UTF8.GetBytes(text);
        bool ordinary = StoragePaths.IsOrdinaryLocalPath(path);
        bool unc = PathUtil.IsUncPath(path) || path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
        if (!ordinary && (!unc || !Path.IsPathFullyQualified(path) || path.Contains(':')))
            throw Fault.New<IOException>(Windows2Msg.ChooseNormalFilePathThisReportText);
        if (unc || PathUtil.IsOnNetwork(path))
        {
            // For a network destination, only a new file has qualified publication semantics.
            ct.ThrowIfCancellationRequested();
            if (atomicOutput)
            {
                if (File.Exists(path)) throw Fault.New<IOException>(Windows2Msg.ChooseNewFileNameThisNetworkText);
                WriteNewAtomic(path, contents, ct, includeBom);
                return null;
            }
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            directOutputStarted();
            Write(file.SafeFileHandle, contents, ct, includeBom);
            return null;
        }

        string extended = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        string native = @"\??\" + extended[4..];
        ct.ThrowIfCancellationRequested();
        int status = TryOpen(null, native, atomicOutput ? ReadAttributes | Synchronize : WriteAccess,
            atomicOutput ? ShareAll : 0, atomicOutput ? Open : Create, NoFollowFile, out var first);
        using (first)
        {
            if (status >= 0 && !atomicOutput)
            {
                directOutputStarted();
                Write(first, contents, ct, includeBom);
                return null;
            }
        }
        if (atomicOutput && status == NameNotFound)
        {
            WriteNewAtomic(path, contents, ct, includeBom);
            return null;
        }
        if (atomicOutput && status >= 0) status = NameCollision;
        if (status != NameCollision) throw Error(status, Windows2Msg.CreateReportFileText);
        if (!allowReplace) throw Fault.New<IOException>(Windows2Msg.FileAlreadyOccupiesSelectedReportNameText);

        ct.ThrowIfCancellationRequested();
        using var expected = OpenOrThrow(null, native, ReadAttributes | Synchronize, ShareAll, Open, NoFollowFile, Windows2Msg.InspectExistingReportDestinationText);
        RequireClearFile(expected);
        var identity = ProtectedHexFile.Identity(expected);
        ct.ThrowIfCancellationRequested();

        if (WindowsFileTransaction.CanEncrypt(expected))
        {
            using var transaction = new WindowsFileTransaction("FileCat metadata report replacement");
            using (var output = transaction.OpenExisting(extended, WriteAccess, ShareRead, Windows2Msg.HoldExistingReportDestinationText))
            {
                RequireClearFile(output);
                if (ProtectedHexFile.Identity(output) != identity) throw Changed();
                Write(output, contents, ct, includeBom);
                ct.ThrowIfCancellationRequested();
                VerifyDestination(native, identity);
            }
            beforeCommit?.Invoke();
            ct.ThrowIfCancellationRequested();
            transaction.Commit(Windows2Msg.CouldNotConfirmReportReplacementCheckText);
            afterCommit?.Invoke();
            try { VerifyDestination(native, identity); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return Windows2Msg.WindowsCommittedReportReplacementFileCatCouldText;
            }
        }
        else
        {
            if (atomicOutput)
            {
                // This volume cannot contain EFS files. Keep text-exchange replacement atomic,
                // while the EFS-capable branch above retains its bound transactional replacement.
                string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".filecat-text-{Guid.NewGuid():N}.tmp");
                bool createdTemporary = false;
                try
                {
                    using (var staged = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        createdTemporary = true;
                        Write(staged.SafeFileHandle, contents, ct, includeBom);
                    }
                    ct.ThrowIfCancellationRequested();
                    using (var current = OpenOrThrow(null, native, ReadAttributes | Synchronize, ShareAll, Open,
                        NoFollowFile, Windows2Msg.RecheckReportDestinationText))
                    {
                        RequireClearFile(current);
                        if (ProtectedHexFile.Identity(current) != identity || WindowsFileTransaction.CanEncrypt(current)) throw Changed();
                    }
                    File.Move(temporary, path, overwrite: true);
                    createdTemporary = false;
                }
                finally { if (createdTemporary && File.Exists(temporary)) File.Delete(temporary); }
                return null;
            }
            using var output = OpenOrThrow(null, native, WriteAccess, ShareRead, Open, NoFollowFile, Windows2Msg.OpenExistingReportDestinationWritingText);
            RequireClearFile(output);
            if (ProtectedHexFile.Identity(output) != identity || WindowsFileTransaction.CanEncrypt(output)) throw Changed();
            ct.ThrowIfCancellationRequested();
            directOutputStarted();
            Write(output, contents, ct, includeBom);
        }
        return null;
    }

    private static void WriteNewAtomic(string path, ReadOnlySpan<byte> contents, CancellationToken ct, bool includeBom)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".filecat-text-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var staged = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                Write(staged.SafeFileHandle, contents, ct, includeBom);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: false);
            created = false;
        }
        finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>
    /// Publishes an already streamed sibling report without replacing an EFS destination. This
    /// guards the destination only; the caller remains responsible for classifying its content.
    /// </summary>
    internal static LocalizedText? PublishStaged(string path, string staged, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        path = Path.GetFullPath(path);
        staged = Path.GetFullPath(staged);
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(staged)) ||
            StringComparer.OrdinalIgnoreCase.Equals(path, staged))
            throw Fault.New<IOException>(Windows2Msg.ReportStageMustSeparateFileDestinationText);
        bool ordinary = StoragePaths.IsOrdinaryLocalPath(path);
        bool unc = PathUtil.IsUncPath(path) || path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase);
        if (!ordinary && (!unc || !Path.IsPathFullyQualified(path) || path.Contains(':')))
            throw Fault.New<IOException>(Windows2Msg.ChooseNormalFilePathThisReportText);
        if (unc || PathUtil.IsOnNetwork(path))
        {
            // Replacement on an unqualified network volume cannot preserve the destination's protection.
            if (File.Exists(path)) throw Fault.New<IOException>(Windows2Msg.ChooseNewFileNameThisNetworkText);
            ct.ThrowIfCancellationRequested();
            File.Move(staged, path, overwrite: false);
            return null;
        }

        string extended = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        string native = @"\??\" + extended[4..];
        int status = TryOpen(null, native, ReadAttributes | Synchronize, ShareAll, Open, NoFollowFile, out var first);
        using (first)
        {
            if (status == NameNotFound)
            {
                ct.ThrowIfCancellationRequested();
                File.Move(staged, path, overwrite: false);
                return null;
            }
            if (status < 0) throw Error(status, Windows2Msg.InspectReportDestinationText);
        }

        using var expected = OpenOrThrow(null, native, ReadAttributes | Synchronize, ShareAll, Open, NoFollowFile,
            Windows2Msg.InspectExistingReportDestinationText);
        RequireClearFile(expected);
        var identity = ProtectedHexFile.Identity(expected);
        ct.ThrowIfCancellationRequested();
        if (WindowsFileTransaction.CanEncrypt(expected))
        {
            using var transaction = new WindowsFileTransaction("FileCat operation report replacement");
            using (var output = transaction.OpenExisting(extended, WriteAccess, ShareRead, Windows2Msg.HoldExistingReportDestinationText))
            {
                RequireClearFile(output);
                if (ProtectedHexFile.Identity(output) != identity) throw Changed();
                CopyStaged(staged, output, ct);
                ct.ThrowIfCancellationRequested();
                VerifyDestination(native, identity);
            }
            ct.ThrowIfCancellationRequested();
            transaction.Commit(Windows2Msg.CouldNotConfirmReportReplacementCheckText);
            try { VerifyDestination(native, identity); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                return Windows2Msg.WindowsCommittedReportReplacementFileCatCouldText;
            }
            return null;
        }

        // A non-encrypting volume keeps the existing atomic rename behavior. Recheck the exact
        // target and volume capability immediately before replacing its name.
        using (var current = OpenOrThrow(null, native, ReadAttributes | Synchronize, ShareAll, Open, NoFollowFile,
            Windows2Msg.RecheckReportDestinationText))
        {
            RequireClearFile(current);
            if (ProtectedHexFile.Identity(current) != identity || WindowsFileTransaction.CanEncrypt(current)) throw Changed();
        }
        ct.ThrowIfCancellationRequested();
        File.Move(staged, path, overwrite: true);
        return null;
    }

    private static void CopyStaged(string staged, SafeFileHandle output, CancellationToken ct)
    {
        using var input = new FileStream(staged, FileMode.Open, FileAccess.Read, FileShare.None, WriteChunkSize,
            FileOptions.SequentialScan);
        var buffer = new byte[WriteChunkSize];
        long written = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int count = input.Read(buffer);
            if (count == 0) break;
            RandomAccess.Write(output, buffer.AsSpan(0, count), written);
            written = checked(written + count);
        }
        ct.ThrowIfCancellationRequested();
        RandomAccess.SetLength(output, written);
        RandomAccess.FlushToDisk(output);
    }

    private static void VerifyDestination(string native, FileIdentity identity)
    {
        using var atPath = OpenOrThrow(null, native, ReadAttributes | Synchronize, ShareAll, Open, NoFollowFile, Windows2Msg.RecheckReportDestinationText);
        RequireClearFile(atPath);
        if (ProtectedHexFile.Identity(atPath) != identity) throw Changed();
    }

    private static void RequireClearFile(SafeFileHandle file)
    {
        var attributes = (FileAttributes)GetBasic(file).FileAttributes;
        if ((attributes & FileAttributes.Encrypted) != 0)
            throw Fault.New<IOException>(Windows2Msg.ChooseDifferentNameExistingFileUsesText);
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw Fault.New<IOException>(Windows2Msg.ChooseOrdinaryFileReportText);
    }

    private static IOException Changed() => Fault.New<IOException>(Windows2Msg.ReportDestinationChangedWhileItBeingText);

    private static void Write(SafeFileHandle file, ReadOnlySpan<byte> contents, CancellationToken ct, bool includeBom)
    {
        ct.ThrowIfCancellationRequested();
        ReadOnlySpan<byte> preamble = includeBom ? Encoding.UTF8.Preamble : ReadOnlySpan<byte>.Empty;
        if (!preamble.IsEmpty) RandomAccess.Write(file, preamble, 0);
        int written = 0;
        while (written < contents.Length)
        {
            ct.ThrowIfCancellationRequested();
            int length = Math.Min(WriteChunkSize, contents.Length - written);
            RandomAccess.Write(file, contents.Slice(written, length), preamble.Length + (long)written);
            written += length;
        }
        ct.ThrowIfCancellationRequested();
        RandomAccess.SetLength(file, preamble.Length + (long)contents.Length);
        RandomAccess.FlushToDisk(file);
    }
}
