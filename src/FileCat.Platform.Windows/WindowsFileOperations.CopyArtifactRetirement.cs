using System.ComponentModel;
using FileCat.Core.FileSystem;
using FileCat.Core.Jobs;
using FileCat.Platform.Windows.Archives;
using FileCat.Platform.Windows.Elevation;
using FileCat.Platform.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static FileCat.Platform.Windows.Elevation.NtFile;

namespace FileCat.Platform.Windows;

public partial class WindowsFileOperations : IWindowsCopyArtifactRetirement
{
    /// <summary>Test-only seam after durable intent and before the held native disposition.</summary>
    internal static readonly AsyncLocal<Action?> BeforeReviewedCopyArtifactRetirement = new();

    DirectCopyCleanupResult IWindowsCopyArtifactRetirement.RetireIncomplete(CopyArtifactReceipt receipt,
        long observedLength, Action recordDurableIntent, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows() || receipt.ExpectedLength is not > 0 ||
            observedLength < 0 || observedLength >= receipt.ExpectedLength || observedLength >= 64L * 1024 * 1024)
            return new(false, "Only a bounded incomplete Windows copy output can be retired.");
        long expectedLength = receipt.ExpectedLength.Value;
        try
        {
            string path = Path.GetFullPath(receipt.Artifact);
            string sourcePath = Path.GetFullPath(receipt.Source);
            PathUtil.RequireOrdinaryWindowsPath(path, allowMissing: false);
            PathUtil.RequireOrdinaryWindowsPath(sourcePath, allowMissing: false);
            string parentPath = Path.GetDirectoryName(path)!;
            string sourceParentPath = Path.GetDirectoryName(sourcePath)!;
            using var parent = LocalIconFileLease.TryOpenDirectory(parentPath, LeaseLinks.Refuse, removable: true);
            using var sourceParent = LocalIconFileLease.TryOpenDirectory(sourceParentPath, LeaseLinks.Refuse,
                removable: true);
            if (parent is null || sourceParent is null)
                return new(false, "The artifact or original source folder cannot be held without following a link.");
            WindowsArchiveNative.Volume(parent.LastHandle); // writable local NTFS and a held disk device
            ct.ThrowIfCancellationRequested();
            // No sharing excludes other writers and renamers from the artifact through the final disposition.
            using var artifact = OpenOrThrow(parent.LastHandle, Path.GetFileName(path),
                ReadData | ReadAttributes | Delete | Synchronize, 0, Open,
                NonDirectoryFile | OpenReparsePoint, "Claim the incomplete copy output");
            using var source = OpenOrThrow(sourceParent.LastHandle, Path.GetFileName(sourcePath),
                ReadData | ReadAttributes | Synchronize, ShareRead, Open,
                NonDirectoryFile | OpenReparsePoint, "Claim the original copy source");
            WindowsArchiveNative.Regular(artifact, expectedLength - 1, artifact: true, mayRename: false);
            WindowsArchiveNative.Regular(source, expectedLength, artifact: false, mayRename: false);
            if (!MatchesReceipt(artifact, receipt, observedLength) ||
                RandomAccess.GetLength(source) != expectedLength ||
                !PrefixMatches(source, artifact, observedLength, ct))
                return new(false, "The incomplete output, original source, or copied bytes changed; nothing was removed.");
            ct.ThrowIfCancellationRequested();
            recordDurableIntent();
            // Parent components cannot be renamed while the lease is open; the exclusive file handle cannot be
            // renamed or written by a peer. Check the same held file once more after the durable record.
            if (!MatchesReceipt(artifact, receipt, observedLength))
                return new(false, "The held output changed after its cleanup intent; inspect the retained journal.", path);
            BeforeReviewedCopyArtifactRetirement.Value?.Invoke();
            WindowsArchiveNative.DeleteExact(artifact); // POSIX disposition only; no pathname or fallback deletion
            return new(true, "The exact incomplete Windows copy output was retired.");
        }
        catch (OperationCanceledException) { return new(false, "Cleanup was canceled before deletion."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
            ArgumentException or NotSupportedException)
        { return new(false, "Native cleanup refused: " + ex.Message, receipt.Artifact); }
    }

    private static bool MatchesReceipt(SafeFileHandle file, CopyArtifactReceipt receipt, long observedLength)
        => string.Equals(ProtectedHexFile.Identity(file).ToString(), receipt.Identity,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(unchecked((ulong)GetBasic(file).CreationTime).ToString("X16"), receipt.BirthStamp,
                StringComparison.OrdinalIgnoreCase) &&
            RandomAccess.GetLength(file) == observedLength;

    private static bool PrefixMatches(SafeFileHandle source, SafeFileHandle artifact, long length,
        CancellationToken ct)
    {
        byte[] sourceBytes = new byte[64 * 1024], artifactBytes = new byte[64 * 1024];
        for (long offset = 0; offset < length;)
        {
            ct.ThrowIfCancellationRequested();
            int count = (int)Math.Min(sourceBytes.Length, length - offset);
            if (!ReadExact(source, sourceBytes.AsSpan(0, count), offset) ||
                !ReadExact(artifact, artifactBytes.AsSpan(0, count), offset) ||
                !sourceBytes.AsSpan(0, count).SequenceEqual(artifactBytes.AsSpan(0, count))) return false;
            offset += count;
        }
        return true;
    }

    private static bool ReadExact(SafeFileHandle file, Span<byte> bytes, long offset)
    {
        while (!bytes.IsEmpty)
        {
            int count = RandomAccess.Read(file, bytes, offset);
            if (count <= 0) return false;
            bytes = bytes[count..];
            offset += count;
        }
        return true;
    }
}
