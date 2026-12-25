using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Records;

public sealed unsafe partial class UnixFileRecords
{
    internal const int FiemapRecordsPerQuery = 512;
    internal const int FiemapQueryLimit = 256;
    internal const int FiemapRecordLimit = 100_000;
    private const int FiemapHeader = 32, FiemapRecordBytes = 56;
    private const uint FiemapLast = 1, FiemapShared = 0x2000;
    private static LocalizedText FiemapSource => RecordsMsg.CallOnRegularFileWithoutSyncText("FIEMAP");

    internal readonly record struct LinuxMappedExtent(ulong Logical, ulong Physical, ulong Length, uint Flags)
    {
        internal bool HasKnownLocation => (Flags & ~(FiemapLast | FiemapShared)) == 0 && Physical != 0;
    }

    internal static ObservedFact<IReadOnlyList<LinuxMappedExtent>> ReadLinuxPinnedExtents(int pin, DetailsIdentity expected, CancellationToken ct)
    {
        var (file, state, reason) = OpenLinuxMetadataDescriptor(pin, expected, FileObjectKind.File, ct);
        using var descriptor = file;
        return file is null ? FiemapUnavailable(state, reason!) : ReadLinuxExtents(file, ct);
    }

    private static ObservedFact<IReadOnlyList<LinuxMappedExtent>> ReadLinuxExtents(SafeFileHandle descriptor, CancellationToken ct) =>
        ReadFiemapPages(buffer =>
        {
            fixed (byte* data = buffer)
                return Ioctl((int)descriptor.DangerousGetHandle(), 0xc020660b /* FS_IOC_FIEMAP */, data) == 0 ? 0 : Marshal.GetLastPInvokeError();
        }, ct);

    private static (SafeFileHandle? File, FactState State, LocalizedText? Reason) OpenLinuxMetadataDescriptor(
        int pin, DetailsIdentity expected, FileObjectKind kind, CancellationToken ct)
    {
        if (kind is not (FileObjectKind.File or FileObjectKind.Directory) || !MatchesLinuxIdentity(pin, expected, kind, ct))
            return (null, FactState.Changed, RecordsMsg.HeldItemNotVerifiedText);
        var (proc, procError) = LinuxPinnedDescriptors.OpenDirectory(ct);
        using var directory = proc;
        if (directory is null)
            return (null, LinuxMetadataFailure(procError), RecordsMsg.DescriptorDirectoryUnavailableText(procError));
        var (descriptor, error) = LinuxPinnedDescriptors.ReopenReadOnly(directory, pin.ToString(CultureInfo.InvariantCulture), ct);
        if (descriptor is null)
            return (null, LinuxMetadataFailure(error), RecordsMsg.PinnedObjectNotReopenedText(error));
        try
        {
            if (MatchesLinuxIdentity(descriptor.DangerousGetHandle().ToInt32(), expected, kind, ct))
                return (descriptor, FactState.Known, null);
        }
        catch { descriptor.Dispose(); throw; }
        descriptor.Dispose();
        return (null, FactState.Changed, RecordsMsg.ReopenedDescriptorIsOtherText);
    }

    private static bool MatchesLinuxIdentity(int fd, DetailsIdentity expected, FileObjectKind kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Span<byte> bytes = stackalloc byte[256];
        bytes.Clear();
        bool success;
        fixed (byte* data = bytes) success = Statx(fd, "", 0x1000 | 0x100 | 0x800, 0x101, data) == 0;
        ct.ThrowIfCancellationRequested();
        return success && (BinaryPrimitives.ReadUInt32LittleEndian(bytes) & 0x101) == 0x101 &&
            KindFromMode(BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..])) == kind && LinuxIdentity(bytes) == expected;
    }

    internal static ObservedFact<IReadOnlyList<LinuxMappedExtent>> ReadFiemapPages(Func<byte[], int> query, CancellationToken ct)
    {
        var buffer = new byte[FiemapHeader + FiemapRecordsPerQuery * FiemapRecordBytes];
        var extents = new List<LinuxMappedExtent>();
        ulong cursor = 0;
        ObservedFact<IReadOnlyList<LinuxMappedExtent>> Result(FactState state, LocalizedText? reason = null) =>
            new(extents.Count > 0 && state != FactState.Known ? FactState.Partial : state, extents.AsReadOnly(), FactScope.ExtentSample, FiemapSource, reason);

        for (int call = 0; call < FiemapQueryLimit; call++)
        {
            ct.ThrowIfCancellationRequested();
            Array.Clear(buffer); // fm_flags is zero and never requests FIEMAP_FLAG_SYNC.
            BinaryPrimitives.WriteUInt64LittleEndian(buffer, cursor);
            BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(8), ulong.MaxValue - cursor);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(24), FiemapRecordsPerQuery);
            int error = query(buffer);
            ct.ThrowIfCancellationRequested();
            if (error != 0) return Result(LinuxMetadataFailure(error), RecordsMsg.MappingQueryFailedText(error));
            uint mapped = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(20));
            if (mapped > FiemapRecordsPerQuery) return Result(FactState.Failed, RecordsMsg.ExtentCountInvalidText);
            if (mapped == 0) return extents.Count == 0 ? Result(FactState.Known) :
                Result(FactState.Partial, RecordsMsg.MappingMadeNoProgressText);
            int pageStart = extents.Count;
            int remaining = FiemapRecordLimit - pageStart;
            bool last = false;
            for (int i = 0; i < mapped && i < remaining; i++)
            {
                int at = FiemapHeader + i * FiemapRecordBytes;
                ulong logical = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(at));
                ulong physical = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(at + 8));
                ulong length = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(at + 16));
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at + 40));
                last = (flags & FiemapLast) != 0;
                var extent = new LinuxMappedExtent(logical, physical, length, flags);
                if (logical < cursor || logical > long.MaxValue || length == 0 || length > (ulong)long.MaxValue - logical ||
                    last && i + 1 != mapped || extent.HasKnownLocation && length > ulong.MaxValue - physical)
                {
                    extents.RemoveRange(pageStart, extents.Count - pageStart);
                    return Result(FactState.Failed, RecordsMsg.MappingExtentInvalidText);
                }
                extents.Add(extent);
                cursor = logical + length;
            }
            // Only FIEMAP_EXTENT_LAST proves a nonempty map reached its end. A short page can still
            // have later extents, so continue from its validated logical cursor.
            if (mapped <= remaining && last) return Result(FactState.Known);
            if (extents.Count == FiemapRecordLimit)
                return Result(FactState.Partial, RecordsMsg.MappingExceedsRecordLimitText(FiemapRecordLimit));
        }
        return Result(FactState.Partial, RecordsMsg.MappingExceededQueryLimitText(FiemapQueryLimit));
    }

    private static FactState LinuxMetadataFailure(int error) => error switch
    {
        1 or 13 or 126 => FactState.Denied,
        25 or 38 or 95 => FactState.Unsupported,
        _ => FactState.Failed,
    };

    private static ObservedFact<IReadOnlyList<LinuxMappedExtent>> FiemapUnavailable(FactState state, LocalizedText reason) =>
        new(state, Array.Empty<LinuxMappedExtent>(), FactScope.ExtentSample, FiemapSource, reason);

    private static FileDetailsReport AddLinuxExtents(FileDetailsReport report, ObservedFact<IReadOnlyList<LinuxMappedExtent>> observation) =>
        report with
        {
            Technical = report.Technical with { Sections = [.. report.Technical.Sections, LinuxExtentSection(observation)],
                Warnings = [RecordsMsg.NotAcquiredValuesAndVolumesText] },
        };

    internal static InspectionSection LinuxExtentSection(ObservedFact<IReadOnlyList<LinuxMappedExtent>> observation)
    {
        var extents = observation.Value!;
        bool complete = observation.State == FactState.Known;
        // Null when the system gave no record and did not say that there is none.
        int? count = complete || extents.Count > 0 ? extents.Count : null;
        var sharing = extents.Any(extent => (extent.Flags & FiemapShared) != 0) ? RecordsMsg.SharedExtentsReportedText
            : count is null ? RecordsMsg.UnavailableText : RecordsMsg.NoRecordReportsSharingText;
        const int displayLimit = 40;
        return new InspectionSection(RecordsMsg.MainStreamExtentRecordsText, [(RecordsMsg.ReturnedExtentRecordsText, count is { } returned ? ReportValues.Count(returned) : RecordsMsg.UnavailableText),
            (RecordsMsg.InventoryText, complete ? RecordsMsg.CompleteText : observation.State.DisplayName()), (RecordsMsg.ExtentSharingText, sharing), (RecordsMsg.SourceText, observation.Source)])
        {
            Table = extents.Count == 0 ? null : new InspectionTable([RecordsMsg.LogicalBytesText, RecordsMsg.LengthText, RecordsMsg.PhysicalBytesText, RecordsMsg.FlagsOfCallText("FIEMAP")],
                extents.Take(displayLimit).Select(extent => new[] { ReportValues.Count(extent.Logical), ReportValues.Count(extent.Length),
                    extent.HasKnownLocation ? ReportValues.Count(extent.Physical) : RecordsMsg.PhysicalLocationUnavailableText, ReportValues.Hex(extent.Flags) }).ToArray())
            { More = extents.Count > displayLimit ? RecordsMsg.ShowingFirstRecordsText(displayLimit) : null },
            Lines = observation.Reason is { } reason ? [reason] : [],
        };
    }

    [LibraryImport("libc", EntryPoint = "fstatfs", SetLastError = true)]
    private static partial int DetailsFstatfs(int fd, byte* buffer);
}
