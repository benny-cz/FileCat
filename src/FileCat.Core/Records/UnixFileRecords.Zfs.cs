using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>How a dataset of ZFS treats upper and lower case in names (its casesensitivity property).</summary>
internal enum ZfsCaseMode { Sensitive, Insensitive, Mixed }

public sealed unsafe partial class UnixFileRecords
{
    private const ulong ZfsSuperMagic = 0x2fc12fc1;
    private static LocalizedText ZfsSpaceSource => RecordsMsg.CallOnHeldZfsObjectText("fstatfs");

    internal sealed record LinuxZfsMount(string? Source, ZfsCaseMode? CaseMode);
    internal sealed record LinuxZfsSpace(UInt128 Total, UInt128 Free, UInt128 Available);

    internal static LinuxZfsMount ParseLinuxZfsMount(string source, string superOptions)
    {
        // OpenZFS escapes spaces in the mounted dataset name before exporting it to procfs.
        string name = source.Replace(@"\040", " ", StringComparison.Ordinal);
        bool valid = name.Length is > 0 and < 256 &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '_' or '-' or '.' or ':' or '@' or ' ');
        ZfsCaseMode? mode = null;
        foreach (var option in superOptions.AsSpan().Split(','))
        {
            ZfsCaseMode? reported = superOptions.AsSpan()[option] switch
            {
                "casesensitive" => ZfsCaseMode.Sensitive,
                "caseinsensitive" => ZfsCaseMode.Insensitive,
                "casemixed" => ZfsCaseMode.Mixed,
                _ => null,
            };
            if (reported is null) continue;
            if (mode is not null) return new(valid ? name : null, null);
            mode = reported;
        }
        return new(valid ? name : null, mode);
    }

    private static FileDetailsReport AddLinuxZfsDataset(FileDetailsReport report, int held, LinuxZfsMount mount, CancellationToken ct)
    {
        Span<byte> buffer = stackalloc byte[256];
        buffer.Clear();
        ct.ThrowIfCancellationRequested();
        int result;
        fixed (byte* data = buffer) result = DetailsFstatfs(held, data);
        int error = result == 0 ? 0 : Marshal.GetLastPInvokeError();
        ct.ThrowIfCancellationRequested();
        var space = result == 0 ? ParseLinuxZfsSpace(buffer) : ZfsSpaceUnavailable(LinuxMetadataFailure(error),
            RecordsMsg.DatasetAccountingFailedText(error));

        var section = new InspectionSection(Fmt.Parts(RecordsMsg.LocationText, RecordsMsg.ZfsDatasetText),
        [
            (RecordsMsg.MountedSourceText, mount.Source is { } name ? ReportValues.Outside(name) : RecordsMsg.UnavailableText),
            (RecordsMsg.MountedCaseModeText, mount.CaseMode is { } mode ? RecordsMsg.ZfsCaseModeNameText(mode) : RecordsMsg.NotInspectedText),
            (RecordsMsg.FilesystemTotalText, space.Describe(value => ToBytes(value.Total))),
            (RecordsMsg.FilesystemFreeText, space.Describe(value => ToBytes(value.Free))),
            (RecordsMsg.AvailableToUserText, space.Describe(value => ToBytes(value.Available))),
            (RecordsMsg.AccountingSourceText, ZfsSpaceSource),
            (RecordsMsg.DatasetCompressionPolicyText, RecordsMsg.NotInspectedText),
            (RecordsMsg.DatasetEncryptionStatusText, RecordsMsg.NotInspectedText),
        ])
        {
            Lines = [RecordsMsg.CountersDescribeFilesystemSpaceText],
        };
        return report with { Technical = report.Technical with { Sections = [.. report.Technical.Sections, section] } };

        static LocalizedText ToBytes(UInt128 bytes) => ReportValues.Bytes((ulong)UInt128.Min(bytes, long.MaxValue));
    }

    internal static ObservedFact<LinuxZfsSpace> ParseLinuxZfsSpace(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length < 80) return ZfsSpaceUnavailable(FactState.Failed, RecordsMsg.AccountingResultIncompleteText);
        if (BinaryPrimitives.ReadUInt64LittleEndian(buffer) != ZfsSuperMagic)
            return ZfsSpaceUnavailable(FactState.Changed, RecordsMsg.FilesystemNotOfMountText);

        ulong blocks = BinaryPrimitives.ReadUInt64LittleEndian(buffer[16..]);
        ulong free = BinaryPrimitives.ReadUInt64LittleEndian(buffer[24..]);
        ulong available = BinaryPrimitives.ReadUInt64LittleEndian(buffer[32..]);
        ulong unit = BinaryPrimitives.ReadUInt64LittleEndian(buffer[72..]); // Linux x64 f_frsize
        if (unit is 0 or > (1UL << 30) || free > blocks || available > free)
            return ZfsSpaceUnavailable(FactState.Failed, RecordsMsg.CountersOutsideRangeText);

        return ObservedFact<LinuxZfsSpace>.Known(new((UInt128)blocks * unit, (UInt128)free * unit, (UInt128)available * unit),
            FactScope.Dataset, ZfsSpaceSource);
    }

    private static ObservedFact<LinuxZfsSpace> ZfsSpaceUnavailable(FactState state, LocalizedText reason) =>
        ObservedFact<LinuxZfsSpace>.Unavailable(state, FactScope.Dataset, ZfsSpaceSource, reason);
}
