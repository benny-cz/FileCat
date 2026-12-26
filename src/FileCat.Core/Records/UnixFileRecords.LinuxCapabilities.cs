using System.Buffers.Binary;
using System.Runtime.InteropServices;
using FileCat.Core.HiddenData;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Records;

public sealed unsafe partial class UnixFileRecords
{
    private static LocalizedText LinuxCapabilitiesSource => RecordsMsg.AttributeFromCallOnFileText("security.capability", "fgetxattr", "ext4");

    private static FileDetailsReport AddLinuxFileCapabilities(FileDetailsReport report, SafeFileHandle? file,
        FactState openState, LocalizedText? openReason, CancellationToken ct)
    {
        var observation = file is null
            ? LinuxCapabilitiesUnavailable(openState, openReason!)
            : ReadLinuxFileCapabilities(file, ct);
        var section = new InspectionSection(RecordsMsg.FileCapabilitiesText, [
            (RecordsMsg.RecordedExecutionAttributesText, observation is { State: FactState.Known, Value: null }
                ? RecordsMsg.NoneReturnedText : observation.Describe(value => value!)),
            (RecordsMsg.ObservationText, observation.Source),
        ])
        {
            Lines = observation is { State: FactState.Known, Value: not null }
                ? [RecordsMsg.ExecutionPolicyAndRootIdText]
                : [],
        };
        return report with { Technical = report.Technical with { Sections = [.. report.Technical.Sections, section] } };
    }

    private static ObservedFact<LocalizedText?> ReadLinuxFileCapabilities(SafeFileHandle file, CancellationToken ct)
    {
        // Read the one fixed-format attribute. A reply above the latest known size is reported as partial.
        Span<byte> bytes = stackalloc byte[24];
        ct.ThrowIfCancellationRequested();
        nint length;
        int error;
        fixed (byte* data = bytes)
        {
            length = LinuxDetailsFGetXattr((int)file.DangerousGetHandle(), "security.capability", data, (nuint)bytes.Length);
            error = length < 0 ? Marshal.GetLastPInvokeError() : 0;
        }
        ct.ThrowIfCancellationRequested();
        if (error == 61) // ENODATA
            return ObservedFact<LocalizedText?>.Known(null, FactScope.Entry, LinuxCapabilitiesSource);
        if (error == 34 || length > bytes.Length) // ERANGE
            return LinuxCapabilitiesUnavailable(FactState.Partial, RecordsMsg.CapabilityAttributeTooLongText(bytes.Length));
        if (error != 0)
            return LinuxCapabilitiesUnavailable(LinuxMetadataFailure(error), RecordsMsg.CapabilityReadFailedText(error));
        return ParseLinuxFileCapabilities(bytes[..(int)length]);
    }

    internal static ObservedFact<LocalizedText?> ParseLinuxFileCapabilities(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4)
            return LinuxCapabilitiesUnavailable(FactState.Failed, RecordsMsg.CapabilityHeaderIncompleteText);
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        int expectedLength = (magic & 0xFF000000) switch { 0x02000000 => 20, 0x03000000 => 24, _ => 0 };
        if (expectedLength == 0 || (magic & 0x00FFFFFE) != 0)
            return LinuxCapabilitiesUnavailable(FactState.Unsupported, RecordsMsg.CapabilityRevisionUnknownText);
        if (bytes.Length != expectedLength || HiddenDataDecoder.Capabilities(bytes) is not { } decoded)
            return LinuxCapabilitiesUnavailable(FactState.Failed, RecordsMsg.CapabilityLengthWrongText);
        return ObservedFact<LocalizedText?>.Known(decoded, FactScope.Entry, LinuxCapabilitiesSource);
    }

    private static ObservedFact<LocalizedText?> LinuxCapabilitiesUnavailable(FactState state, LocalizedText reason) =>
        ObservedFact<LocalizedText?>.Unavailable(state, FactScope.Entry, LinuxCapabilitiesSource, reason);

    [LibraryImport("libc", EntryPoint = "fgetxattr", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint LinuxDetailsFGetXattr(int fd, [Technical] string name, byte* value, nuint size);
}
