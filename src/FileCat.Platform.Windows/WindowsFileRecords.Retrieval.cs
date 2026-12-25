using System.Buffers.Binary;
using System.ComponentModel;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

public sealed unsafe partial class WindowsFileRecords
{
    internal const int RetrievalRecordLimit = 4096;
    internal const int RetrievalQueryLimit = 32;
    private static LocalizedText RetrievalSource => WindowsMsg.CallOnHeldStreamText("FSCTL_GET_RETRIEVAL_POINTERS");

    internal static ObservedFact<IReadOnlyList<NtfsRun>> ReadRetrievalPointers(
        Func<long, byte[], (int Error, int Returned)> query, CancellationToken ct)
    {
        const int headerBytes = 16, recordBytes = 16;
        var records = new List<NtfsRun>();
        var output = new byte[16 * 1024];
        long cursor = 0;

        ObservedFact<IReadOnlyList<NtfsRun>> Result(FactState state, LocalizedText? reason = null) =>
            new(records.Count > 0 && state != FactState.Known ? FactState.Partial : state,
                records.ToArray(), FactScope.ExtentSample, RetrievalSource, reason);

        for (int call = 0; call < RetrievalQueryLimit; call++)
        {
            ct.ThrowIfCancellationRequested();
            var (error, returned) = query(cursor, output);
            ct.ThrowIfCancellationRequested();
            if (error == ErrorHandleEof)
                return cursor == 0 ? Result(FactState.Known)
                    : Result(FactState.Changed, WindowsMsg.MappingEndedEarlyText);
            if (error is not (0 or ErrorMoreData))
            {
                var state = error switch { 1 or 50 => FactState.Unsupported, 5 => FactState.Denied, _ => FactState.Failed };
                return Result(state, Fmt.Sentences(WindowsMsg.MappingQueryFailedText(error), SystemText(error)));
            }
            if (returned < headerBytes || returned > output.Length || (returned - headerBytes) % recordBytes != 0)
                return Result(FactState.Failed, WindowsMsg.MappingLengthInvalidText);
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(output);
            if (count != (returned - headerBytes) / recordBytes)
                return Result(FactState.Failed, WindowsMsg.MappingCountWrongText);
            long previous = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(8));
            if (previous != cursor)
                return Result(FactState.Failed, WindowsMsg.MappingStartWrongText);
            if (count == 0)
                return error == 0 && cursor == 0 ? Result(FactState.Known)
                    : Result(FactState.Failed, WindowsMsg.MappingNoRecordsText);
            int pageStart = records.Count;
            int remaining = RetrievalRecordLimit - pageStart;
            for (int i = 0; i < count && i < remaining; i++)
            {
                int at = headerBytes + i * recordBytes;
                long next = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(at));
                long lcn = BinaryPrimitives.ReadInt64LittleEndian(output.AsSpan(at + 8));
                if (next <= previous || lcn < -1 || lcn >= 0 && next - previous > long.MaxValue - lcn)
                {
                    records.RemoveRange(pageStart, records.Count - pageStart);
                    return Result(FactState.Failed, WindowsMsg.MappingExtentInvalidText);
                }
                records.Add(new(previous, lcn, next - previous));
                previous = next;
            }
            if (error == 0 && count <= remaining) return Result(FactState.Known);
            if (records.Count == RetrievalRecordLimit)
                return Result(FactState.Partial, WindowsMsg.MappingExceedsRecordLimitText(RetrievalRecordLimit));
            cursor = previous;
        }
        return Result(FactState.Partial, WindowsMsg.MappingExceededQueryLimitText(RetrievalQueryLimit));
    }

    /// <summary>Whether an inventory is whole, in the words of its field.</summary>
    private static LocalizedText InventoryState(FactState state) => state == FactState.Known ? WindowsMsg.InventoryCompleteText : state.DisplayName();

    private static InspectionSection RetrievalSection(SafeFileHandle item, CancellationToken ct)
    {
        var observation = ReadRetrievalPointers((cursor, output) =>
        {
            Span<byte> startingVcn = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(startingVcn, cursor);
            int error = Ioctl(item, FsctlGetRetrievalPointers, startingVcn, output, out int returned);
            return (error, returned);
        }, ct);
        var records = observation.Value!;
        bool complete = observation.State == FactState.Known;
        var returnedCount = complete || records.Count > 0 ? ReportValues.Count(records.Count) : WindowsMsg.ValueUnavailableText;
        const int displayLimit = 40;
        return new(WindowsMsg.SectionExtentRecordsText,
            [(WindowsMsg.FieldReturnedExtentsText, returnedCount), (WindowsMsg.FieldInventoryText, InventoryState(observation.State)), (WindowsMsg.FieldSourceText, observation.Source)])
        {
            Table = records.Count == 0 ? null : new InspectionTable([WindowsMsg.ColumnStartVcnText, WindowsMsg.ColumnClustersText, WindowsMsg.ColumnVolumeLcnText],
                [.. records.Take(displayLimit).Select(run => new[] { ReportValues.Count(run.Vcn), ReportValues.Count(run.Length),
                    run.Lcn < 0 ? WindowsMsg.UnallocatedOrCompressedText : ReportValues.Count(run.Lcn) })])
            { More = records.Count > displayLimit ? WindowsMsg.ShowingFirstRecordsText(displayLimit) : null },
            Lines = observation.Reason is { } reason ? [reason] : [],
        };
    }
}
