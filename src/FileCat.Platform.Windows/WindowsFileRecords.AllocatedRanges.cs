using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

public sealed unsafe partial class WindowsFileRecords
{
    internal const int AllocatedRangeRecordLimit = 100_000;
    internal const int AllocatedRangeQueryLimit = 256;
    private static LocalizedText RangeSource => WindowsMsg.CallOnHeldStreamText("FSCTL_QUERY_ALLOCATED_RANGES");

    internal static ObservedFact<IReadOnlyList<WindowsStorageTransforms.AllocatedRange>> ReadAllocatedRangePages(long eof,
        Func<long, long, byte[], (int Error, int Returned)> query, CancellationToken ct)
    {
        const int recordBytes = 16;
        var ranges = new List<WindowsStorageTransforms.AllocatedRange>();
        var output = new byte[16 * 1024];
        long cursor = 0;
        ObservedFact<IReadOnlyList<WindowsStorageTransforms.AllocatedRange>> Result(FactState state, LocalizedText? reason = null) =>
            new(ranges.Count > 0 && state != FactState.Known ? FactState.Partial : state,
                ranges.AsReadOnly(), FactScope.MainData, RangeSource, reason);

        ct.ThrowIfCancellationRequested();
        if (eof < 0) return Result(FactState.Failed, WindowsMsg.StreamSizeInvalidText);
        if (eof == 0) return Result(FactState.Known);
        for (int call = 0; call < AllocatedRangeQueryLimit; call++)
        {
            ct.ThrowIfCancellationRequested();
            var (error, returned) = query(cursor, eof - cursor, output);
            ct.ThrowIfCancellationRequested();
            if (error is not (0 or ErrorMoreData))
                return Result(RangeFailure(error), Fmt.Sentences(WindowsMsg.RangeQueryFailedText(error), SystemText(error)));
            if (returned < 0 || returned > output.Length || returned % recordBytes != 0 || error == ErrorMoreData && returned == 0)
                return Result(FactState.Failed, WindowsMsg.RangeLengthInvalidText);
            if (returned == 0 && cursor != 0)
                return Result(FactState.Changed, WindowsMsg.RangeInventoryEndedEarlyText);
            int count = returned / recordBytes;
            int pageStart = ranges.Count;
            int remaining = AllocatedRangeRecordLimit - pageStart;
            for (int i = 0; i < count && i < remaining; i++)
            {
                int at = i * recordBytes;
                long offset = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(at));
                long length = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(at + 8));
                if (offset < cursor || offset >= eof || length <= 0 || length > long.MaxValue - offset)
                {
                    ranges.RemoveRange(pageStart, ranges.Count - pageStart);
                    return Result(FactState.Failed, WindowsMsg.RangeInvalidText);
                }
                cursor = Math.Min(eof, offset + length); // The native terminal range can extend past logical EOF.
                ranges.Add(new(offset, cursor - offset));
            }
            if (error == 0 && count <= remaining) return Result(FactState.Known);
            if (ranges.Count == AllocatedRangeRecordLimit)
                return Result(FactState.Partial, WindowsMsg.RangesExceedRecordLimitText(AllocatedRangeRecordLimit));
            if (cursor == eof) return Result(FactState.Failed, WindowsMsg.RangesAfterEndText);
        }
        return Result(FactState.Partial, WindowsMsg.RangesExceededQueryLimitText(AllocatedRangeQueryLimit));
    }

    private static InspectionSection AllocatedRangesSection(SafeFileHandle item, ReadOnlySpan<byte> fileId, long eof, CancellationToken ct)
    {
        ObservedFact<IReadOnlyList<WindowsStorageTransforms.AllocatedRange>> Unavailable(FactState state, LocalizedText reason) =>
            new(state, Array.Empty<WindowsStorageTransforms.AllocatedRange>(), FactScope.MainData, RangeSource, reason);

        ObservedFact<IReadOnlyList<WindowsStorageTransforms.AllocatedRange>> Observe(ReadOnlySpan<byte> expectedId)
        {
            // Read-only metadata query with a data-access requirement. Keep the original handle, exclude observed
            // recall-managed objects, and reopen the same local file without reparse processing.
            ct.ThrowIfCancellationRequested();
            Span<byte> initial = stackalloc byte[24];
            if (!TryRangeFacts(item, initial, eof, ct))
                return Unavailable(FactState.Changed, WindowsMsg.StreamChangedBeforeQueryText);
            if (WindowsStorageTransforms.SyncRootProblem(item, ct) is { } cloud)
                return Unavailable(FactState.NotInspected, cloud.Text);
            // Local NTFS rejects FILE_FLAG_OPEN_NO_RECALL in ReOpenFile. No original pathname is reopened.
            using var file = ReOpenForRanges(item, FileReadData | FileReadAttributes | Synchronize, ShareAll, OpenReparsePoint);
            int error = file.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
            ct.ThrowIfCancellationRequested();
            if (file.IsInvalid) return Unavailable(RangeFailure(error), Fmt.Sentences(WindowsMsg.StreamNotReopenedText, SystemText(error)));
            Span<byte> before = stackalloc byte[24], after = stackalloc byte[24], id = stackalloc byte[24];
            bool sameFile = Info(file, 18 /* FileIdInfo */, id) && id.SequenceEqual(expectedId);
            ct.ThrowIfCancellationRequested();
            if (!sameFile)
                return Unavailable(FactState.Changed, WindowsMsg.MappingDescriptorOtherText);
            if (!TryRangeFacts(file, before, eof, ct) || !initial.SequenceEqual(before))
                return Unavailable(FactState.Changed, WindowsMsg.StreamChangedBeforeQueryText);
            var result = ReadAllocatedRangePages(eof, (cursor, length, output) =>
            {
                Span<byte> input = stackalloc byte[16];
                BinaryPrimitives.WriteInt64LittleEndian(input, cursor);
                BinaryPrimitives.WriteInt64LittleEndian(input[8..], length);
                int status = Ioctl(file, FsctlQueryAllocatedRanges, input, output, out int returned);
                return (status, returned);
            }, ct);
            if (!TryRangeFacts(file, after, eof, ct) || !before.SequenceEqual(after))
                return result with { State = result.Value!.Count > 0 ? FactState.Partial : FactState.Changed,
                    Reason = WindowsMsg.StreamChangedDuringInventoryText };
            return result;
        }

        var observation = Observe(fileId);
        var ranges = observation.Value!;
        bool complete = observation.State == FactState.Known;
        bool available = complete || ranges.Count > 0;
        const int displayLimit = 40;
        return new(WindowsMsg.SectionAllocatedRangesText,
            [(WindowsMsg.FieldReturnedRangesText, available ? ReportValues.Count(ranges.Count) : WindowsMsg.ValueUnavailableText),
             (WindowsMsg.FieldBytesInRangesText, available ? ReportValues.Count(ranges.Sum(range => range.Length)) : WindowsMsg.ValueUnavailableText),
             (WindowsMsg.FieldInventoryText, InventoryState(observation.State)), (WindowsMsg.FieldSourceText, observation.Source)])
        {
            Table = ranges.Count == 0 ? null : new InspectionTable([WindowsMsg.ColumnLogicalOffsetText, WindowsMsg.ColumnLengthText],
                [.. ranges.Take(displayLimit).Select(range => new[] { ReportValues.Count(range.Offset), ReportValues.Count(range.Length) })])
            { More = ranges.Count > displayLimit ? WindowsMsg.ShowingFirstRangesText(displayLimit) : null },
            Lines = observation.Reason is { } reason ? [reason, WindowsMsg.RangesCanHoldZerosText] : [WindowsMsg.RangesCanHoldZerosText],
        };
    }

    private static bool TryRangeFacts(SafeFileHandle file, Span<byte> standard, long eof, CancellationToken ct)
    {
        const uint ineligible = (uint)(FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Directory) | 0x580000u;
        Span<byte> basic = stackalloc byte[40];
        ct.ThrowIfCancellationRequested();
        bool valid = Info(file, 0 /* FileBasicInfo */, basic) && (BinaryPrimitives.ReadUInt32LittleEndian(basic[32..]) & ineligible) == 0;
        ct.ThrowIfCancellationRequested();
        if (!valid) return false;
        standard.Clear();
        bool size = Info(file, 1 /* FileStandardInfo */, standard) && BinaryPrimitives.ReadInt64LittleEndian(standard[8..]) == eof;
        ct.ThrowIfCancellationRequested();
        return size;
    }

    private static FactState RangeFailure(int error) => error switch { 1 or 50 => FactState.Unsupported, 5 => FactState.Denied, _ => FactState.Failed };

    [LibraryImport("kernel32.dll", EntryPoint = "ReOpenFile", SetLastError = true)]
    private static partial SafeFileHandle ReOpenForRanges(SafeFileHandle original, uint access, uint share, uint flags);
}
