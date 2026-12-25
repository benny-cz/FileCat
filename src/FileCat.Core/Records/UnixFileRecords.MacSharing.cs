using System.Buffers.Binary;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

public sealed partial class UnixFileRecords
{
    private static LocalizedText MacSharingSource => RecordsMsg.DarwinExtendedFieldsText("getattrlist");

    private static FileDetailsReport AddMacApfsSharing(FileDetailsReport report, ReadOnlySpan<byte> initial, CancellationToken ct)
    {
        InspectionSection section;
        try
        {
            byte[] fields = ReadMacDetailsFields(report.Summary.Path, ct, apfsSharing: true);
            var sampled = ParseMacDetails(report.Summary.Path, fields).Summary;
            section = sampled.Kind == FileObjectKind.File && sampled.Identity.State == FactState.Known &&
                sampled.Identity.Value == report.Summary.Identity.Value && sampled.NativeAttributes.State == FactState.Known &&
                (sampled.NativeAttributes.Value & MacMaterializationPolicy.DatalessFlag) == 0 && HasMacIdentityTimestamps(initial) && HasMacIdentityTimestamps(fields) &&
                initial.Slice(32, 16).SequenceEqual(fields.AsSpan(32, 16)) && initial.Slice(64, 16).SequenceEqual(fields.AsSpan(64, 16))
                ? ParseMacApfsSharing(fields)
                : Unavailable(FactState.Changed, RecordsMsg.SecondSampleNotSameFileText);
        }
        catch (FileNotFoundException) { section = Unavailable(FactState.Changed, RecordsMsg.FileDisappearedText); }
        catch (UnauthorizedAccessException) { section = Unavailable(FactState.Denied, RecordsMsg.SharingFieldsDeniedText); }
        catch (IOException ex) when (ex.HResult == MacMaterializationPolicy.Required)
        { section = Unavailable(FactState.NotInspected, MacMaterializationPolicy.RequiredReason); }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        { section = Unavailable(FactState.Failed, RecordsMsg.NoUsableSharingObservationText); }
        return report with { Technical = report.Technical with { Sections = [.. report.Technical.Sections, section] } };

        static InspectionSection Unavailable(FactState state, LocalizedText reason) => new(RecordsMsg.ApfsFileSharingText,
            [(RecordsMsg.ObservationText, Fmt.LabelValue(state.DisplayName(), reason)), (RecordsMsg.SourceText, MacSharingSource)]);
    }

    private static InspectionSection ParseMacApfsSharing(ReadOnlySpan<byte> fields)
    {
        int length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(fields)); // The common parser validated the response first.
        uint mask = BinaryPrimitives.ReadUInt32LittleEndian(fields[20..]);
        var privateBytes = length >= 148 ? BinaryPrimitives.ReadInt64LittleEndian(fields[140..]) : -1;
        var privateSize = Field(0x8, length >= 148 && privateBytes >= 0, privateBytes);
        var clone = Field(0x100, length >= 156, length >= 156 ? BinaryPrimitives.ReadUInt64LittleEndian(fields[148..]) : 0);
        var flags = Field(0x200, length >= 164, length >= 164 ? BinaryPrimitives.ReadUInt64LittleEndian(fields[156..]) : 0);
        return new(RecordsMsg.ApfsFileSharingText, [(RecordsMsg.PrivateBytesReportedText, privateSize.Describe(RecordText.Bytes)),
            (RecordsMsg.CloneIdText, clone.Describe(id => id == 0 ? RecordsMsg.NoneReportedText : ReportValues.Code($"0x{id:X16}"))),
            (RecordsMsg.SharingText, flags.Describe(value => (value & 0x40) != 0 ? RecordsMsg.AllBlocksSharedText :
                (value & 1) != 0 ? RecordsMsg.MayShareBlocksText : RecordsMsg.NoSharingFlagText)),
            (RecordsMsg.SparseRepresentationFlagText, flags.Describe(value => (value & 0x10) != 0 ? RecordsMsg.FlagIsSetText : RecordsMsg.FlagIsClearText)),
            (RecordsMsg.ExtendedFlagsText, flags.Describe(ReportValues.Hex)), (RecordsMsg.SourceText, MacSharingSource)])
        {
            Lines = [RecordsMsg.FieldsDescribeOneFileText],
        };

        ObservedFact<T> Field<T>(uint bit, bool valid, T value) => (mask & bit) == 0
            ? ObservedFact<T>.Unavailable(FactState.Unsupported, FactScope.Entry, MacSharingSource, RecordsMsg.DarwinFieldMissingText)
            : valid ? ObservedFact<T>.Known(value, FactScope.Entry, MacSharingSource)
                : ObservedFact<T>.Unavailable(FactState.Failed, FactScope.Entry, MacSharingSource, RecordsMsg.FieldWithoutScalarText);
    }
}
