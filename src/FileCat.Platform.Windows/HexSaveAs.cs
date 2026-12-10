using System.ComponentModel;
using System.Runtime.InteropServices;
using FileCat.Core.Content;
using FileCat.Core.FileSystem;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <param name="BytesWritten">Bytes actually written; less than the length when holes of a sparse source stayed holes.</param>
/// <param name="Sparse">The new file kept the source's unallocated ranges as holes.</param>
/// <param name="OriginMark">The source's Mark-of-the-Web: <c>Copied</c>, <c>None</c> (the source had none), or <c>Lost</c>.</param>
public sealed record HexSaveAsResult(long BytesWritten, bool Sparse, HexOriginMark OriginMark)
{
    /// <summary>The destination required writing bytes from holes that could have stayed unallocated.</summary>
    public bool ExpandedSparseHoles { get; init; }
}

public enum HexOriginMark { None, Copied, Lost }

/// <summary>Write a new file from a protected baseline plus sparse edits; never overwrite a target.</summary>
public static partial class HexSaveAs
{
    private const string ZoneStream = ":Zone.Identifier";
    private const int MaxOriginMarkBytes = 64 * 1024;
    private const int ChunkBytes = 1024 * 1024;
    private const long FreeSpaceMargin = 64L * 1024 * 1024;

    /// <summary>
    /// Copies the edited content to a temporary sibling, flushes it, and publishes it under <paramref name="destination"/>
    /// only if that name is still free. A sparse source keeps its holes where the destination volume supports them.
    /// </summary>
    public static HexSaveAsResult CreateNew(ProtectedHexFile source, HexPatchOverlay overlay, string destination,
        CancellationToken ct = default, IProgress<(long Done, long Total)>? progress = null,
        DestinationPathReview? reviewedDestination = null)
    {
        using var review = Prepare(source, overlay, destination);
        return CreateNew(review, ct, progress, reviewedDestination);
    }

    internal static HexOutputReview Prepare(ProtectedHexFile source, HexPatchOverlay overlay, string destination) =>
        HexOutputReview.Prepare(source, overlay, destination, HexOutputKind.SaveAs);

    internal static HexSaveAsResult CreateNew(HexOutputReview review, CancellationToken ct = default,
        IProgress<(long Done, long Total)>? progress = null, DestinationPathReview? reviewedDestination = null)
    {
        review.Begin(HexOutputKind.SaveAs, ct);
        var source = review.Source;
        var before = source.GetRevision();
        var sparseLayout = OperatingSystem.IsWindows() ? WindowsStorageTransforms.ReadSparseLayout(source.Handle, ct) : null;
        if ((sparseLayout is not null) != source.IsSparse || sparseLayout is not null && sparseLayout.Length != source.Length)
            throw new IOException("The source sparse state changed. Reopen it before saving a copy.");
        var regions = sparseLayout is null ? [(0L, source.Length)] : Merge(sparseLayout.Ranges, review.Ranges);
        long needed = regions.Sum(r => r.Length);
        bool hasOmittedHoles = needed < source.Length;
        long free = FreeBytes(Path.GetDirectoryName(review.Destination)!);
        if (free >= 0 && needed > free - FreeSpaceMargin)
            throw new IOException($"The destination drive has {Format(free)} free, but the new file needs about {Format(needed)}. Choose another drive or free up space.");

        (long Written, bool Sparse) Write(SafeFileHandle output)
        {
            bool sparse = sparseLayout is not null && TrySetSparse(output);
            if (!sparse && sparseLayout is not null)
            {
                // Holes must be written as zeros on a volume without sparse files.
                regions = [(0L, source.Length)];
                needed = source.Length;
                if (free >= 0 && needed > free - FreeSpaceMargin)
                    throw new IOException($"The destination drive cannot keep the file sparse, and writing all {Format(needed)} does not fit in {Format(free)} of free space.");
            }
            var buffer = new byte[ChunkBytes];
            long written = 0, lastReport = 0;
            foreach (var (start, length) in regions)
            {
                for (long offset = start, end = start + length; offset < end;)
                {
                    ct.ThrowIfCancellationRequested();
                    if (OperatingSystem.IsWindows()) review.RequireSourceProtection();
                    int want = (int)Math.Min(buffer.Length, end - offset);
                    int read = review.Overlay.Read(offset, buffer.AsSpan(0, want));
                    if (read != want) throw new IOException($"Could not read the source at 0x{offset:X}.");
                    if (OperatingSystem.IsWindows()) review.RequireSourceProtection();
                    RandomAccess.Write(output, buffer.AsSpan(0, read), offset);
                    offset += read;
                    written += read;
                    if (Environment.TickCount64 - lastReport >= 100)
                    {
                        lastReport = Environment.TickCount64;
                        progress?.Report((written, needed));
                    }
                }
            }
            progress?.Report((written, needed));
            RandomAccess.SetLength(output, source.Length);
            RandomAccess.FlushToDisk(output);
            return (written, sparse);
        }

        void Revalidate()
        {
            ct.ThrowIfCancellationRequested();
            review.RequireSourceProtection();
            source.ValidateForSave(review.Ranges);
            if (before is null || source.GetRevision() != before)
                throw new IOException("Another program wrote the file while it was being copied, so the new file was not kept: it could mix old and new bytes. Save As again.");
            if (OperatingSystem.IsWindows() && !WindowsStorageTransforms.SparseLayout.SameHoles(sparseLayout,
                    WindowsStorageTransforms.ReadSparseLayout(source.Handle, ct)))
                throw new IOException("The source's allocated ranges changed while it was being copied. Review it and save again.");
        }

        if (review.NeedsEfsConsent)
            return review.PublishBound(stream =>
            {
                var (written, sparse) = Write(stream.SafeFileHandle);
                var mark = ReadWindowsOriginMark(source);
                review.RequireSourceProtection();
                if (mark is not null) review.CopyDownloadMark(stream.SafeFileHandle, mark);
                Revalidate();
                return new HexSaveAsResult(written, sparse, mark is null ? HexOriginMark.None : HexOriginMark.Copied)
                    { ExpandedSparseHoles = hasOmittedHoles && !sparse };
            }, ct);

        if (OperatingSystem.IsLinux())
        {
            (long Written, bool Sparse) result = default;
            HexOriginMark mark = HexOriginMark.None;
            LinuxReviewedTextOutput.SaveNewStage(review.Destination, output =>
            {
                result = Write(output);
                mark = CopyLinuxOriginMark(source, output);
            }, () => ct.ThrowIfCancellationRequested(), () => { }, ct,
                reviewedDestination ?? review.ReviewedDestination, Revalidate);
            return new HexSaveAsResult(result.Written, result.Sparse, mark)
                { ExpandedSparseHoles = hasOmittedHoles && !result.Sparse };
        }

        bool created = false;
        try
        {
            (long Written, bool Sparse) result;
            using (var output = File.OpenHandle(review.Temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                created = true;
                result = Write(output);
            }
            var mark = CopyOriginMark(source, review.Temporary);
            Revalidate();
            File.Move(review.Temporary, review.Destination, overwrite: false);
            created = false;
            return new HexSaveAsResult(result.Written, result.Sparse, mark)
                { ExpandedSparseHoles = hasOmittedHoles && !result.Sparse };
        }
        finally { if (created && File.Exists(review.Temporary)) File.Delete(review.Temporary); }
    }

    /// <summary>
    /// Mark-of-the-Web is security metadata (plan §8.1): a derived copy of downloaded content keeps it (on Linux and
    /// macOS, the extended attributes that stand for it).
    /// </summary>
    private static HexOriginMark CopyOriginMark(ProtectedHexFile source, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            var unix = new UnixFileOperations();
            if (unix.ReadOriginMark(source.LocalPath!) is not { } origin) return HexOriginMark.None;
            return unix.WriteOriginMark(target, origin) ? HexOriginMark.Copied : HexOriginMark.Lost;
        }
        var mark = ReadWindowsOriginMark(source);
        if (mark is null) return HexOriginMark.None;
        try
        {
            using var output = new FileStream(target + ZoneStream, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(mark);
            output.Flush(flushToDisk: true);
            return HexOriginMark.Copied;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException("The download mark could not be copied, so Save As did not publish a copy.", ex);
        }
    }

    private static HexOriginMark CopyLinuxOriginMark(ProtectedHexFile source, SafeFileHandle target)
    {
        string? origin = UnixFileOperations.ReadLinuxOriginMark(source.Handle);
        if (origin is null) return HexOriginMark.None;
        if (!UnixFileOperations.WriteLinuxOriginMark(target, origin))
            throw new IOException("The source download origin mark could not be kept, so Save As did not publish a copy.");
        return HexOriginMark.Copied;
    }

    private static byte[]? ReadWindowsOriginMark(ProtectedHexFile source)
    {
        // File.Exists also returns false for inaccessible streams. Treat only a missing stream as unmarked;
        // a sharing violation or read failure must not publish an unmarked derivative.
        FileStream input;
        try { input = new FileStream(source.LocalPath! + ZoneStream, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new IOException("The source download mark could not be read, so Save As did not publish a copy.", ex);
        }
        byte[] mark;
        using (input)
        {
            if (ProtectedHexFile.Identity(input.SafeFileHandle) != source.FileIdentity)
                throw new IOException("The source download mark no longer belongs to the file being copied.");
            if (input.Length > MaxOriginMarkBytes)
                throw new IOException("The source download mark exceeds the supported 64 KiB limit, so Save As did not publish a copy.");
            mark = new byte[MaxOriginMarkBytes + 1];
            int read = 0;
            while (read < mark.Length)
            {
                int count = input.Read(mark, read, mark.Length - read);
                if (count == 0) break;
                read += count;
            }
            if (read > MaxOriginMarkBytes)
                throw new IOException("The source download mark grew beyond the supported 64 KiB limit, so Save As did not publish a copy.");
            Array.Resize(ref mark, read);
        }
        return mark;
    }

    /// <summary>Allocated ranges plus edited ranges (which may fall into holes), sorted and merged.</summary>
    private static List<(long Start, long Length)> Merge(WindowsStorageTransforms.AllocatedRange[] allocated, IReadOnlyList<HexPatchRange> edits)
    {
        var all = allocated.Select(range => (range.Offset, range.Length))
            .Concat(edits.Select(e => (e.Offset, (long)e.Original.Length))).OrderBy(range => range.Item1);
        var merged = new List<(long Start, long Length)>();
        foreach (var (start, length) in all)
        {
            if (merged.Count > 0 && start <= merged[^1].Start + merged[^1].Length)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, Math.Max(last.Length, start + length - last.Start));
            }
            else merged.Add((start, length));
        }
        return merged;
    }

    private static unsafe bool TrySetSparse(SafeFileHandle handle)
    {
        const uint SetSparse = 0x000900C4;
        if (DeviceIoControl(handle, SetSparse, null, 0, null, 0, out _, IntPtr.Zero)) return true;
        int error = Marshal.GetLastPInvokeError();
        if (error is 1 or 50 or 87) return false; // Unsupported control on the destination filesystem.
        throw new Win32Exception(error, "The new file's sparse allocation could not be set.");
    }

    private static long FreeBytes(string directory)
    {
        if (!OperatingSystem.IsWindows())
        {
            try { return UnixFiles.MountOf(Path.GetFullPath(directory))?.AvailableFreeSpace ?? -1; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return -1; }
        }
        return Native.NativeMethods.GetDiskFreeSpaceEx(directory, out ulong available, out _, out _) ? (long)Math.Min(available, long.MaxValue) : -1;
    }

    private static string Format(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GiB" : $"{bytes / (double)(1L << 20):0.#} MiB";

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool DeviceIoControl(SafeFileHandle device, uint code, void* input, uint inputSize,
        void* output, uint outputSize, out uint returned, IntPtr overlapped);
}
