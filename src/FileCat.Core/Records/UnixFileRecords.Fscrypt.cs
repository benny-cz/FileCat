using System.Buffers.Binary;
using System.Runtime.InteropServices;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Records;

public sealed unsafe partial class UnixFileRecords
{
    private static LocalizedText FscryptSource => RecordsMsg.CallOnHeldObjectOfText("FS_IOC_GET_ENCRYPTION_POLICY_EX", "ext4");
    private static LocalizedText FscryptKeySource => RecordsMsg.CallOnSameDescriptorOfText("FS_IOC_GET_ENCRYPTION_KEY_STATUS", "ext4");
    internal readonly record struct LinuxFscryptPolicy(int Version, byte ContentsMode, byte FilenamesMode, byte Flags);
    internal enum LinuxFscryptKeyStatus { Absent = 1, Present = 2, IncompletelyRemoved = 3 }

    private static ObservedFact<LinuxFscryptPolicy?> ReadLinuxFscrypt(SafeFileHandle file, Span<byte> bytes, CancellationToken ct)
    {
        // The x64 ioctl number encodes only the size field and version byte, although the kernel
        // writes up to the caller's capacity. Leave room for the largest qualified policy (v2).
        const ulong getPolicy = 0xc0096616;
        bytes.Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, 24);
        ct.ThrowIfCancellationRequested();
        int error;
        fixed (byte* data = bytes)
            error = Ioctl((int)file.DangerousGetHandle(), getPolicy, data) == 0 ? 0 : Marshal.GetLastPInvokeError();
        ct.ThrowIfCancellationRequested();
        return error switch
        {
            0 => ParseLinuxFscryptPolicy(bytes),
            61 => ObservedFact<LinuxFscryptPolicy?>.Known(null, FactScope.Entry, FscryptSource), // ENODATA
            22 => FscryptUnavailable(FactState.Unsupported, RecordsMsg.PolicyVersionNotRecognizedText),
            75 => FscryptUnavailable(FactState.Partial, RecordsMsg.PolicyExceedsViewText(24)),
            _ => FscryptUnavailable(LinuxMetadataFailure(error), RecordsMsg.PolicyQueryFailedText(error)),
        };
    }

    internal static ObservedFact<LinuxFscryptPolicy?> ParseLinuxFscryptPolicy(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 9) return FscryptUnavailable(FactState.Failed, RecordsMsg.PolicyHeaderTruncatedText);
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(bytes);
        if (size == 0 || size > (ulong)(bytes.Length - 8))
            return FscryptUnavailable(FactState.Failed, RecordsMsg.PolicyLengthWrongText);

        int version = bytes[8] switch { 0 => 1, 2 => 2, _ => 0 };
        if (version == 0) return FscryptUnavailable(FactState.Unsupported, RecordsMsg.PolicyVersionByteUnknownText(bytes[8]));
        if (size != (version == 1 ? 12u : 24u))
            return FscryptUnavailable(FactState.Failed, RecordsMsg.PolicyLengthNotOfVersionText);
        return ObservedFact<LinuxFscryptPolicy?>.Known(new LinuxFscryptPolicy(version, bytes[9], bytes[10], bytes[11]), FactScope.Entry, FscryptSource);
    }

    private static ObservedFact<LinuxFscryptPolicy?> FscryptUnavailable(FactState state, LocalizedText reason) =>
        ObservedFact<LinuxFscryptPolicy?>.Unavailable(state, FactScope.Entry, FscryptSource, reason);

    private static ObservedFact<LinuxFscryptKeyStatus> ReadLinuxFscryptKeyStatus(SafeFileHandle file,
        ReadOnlySpan<byte> identifier, CancellationToken ct)
    {
        // fscrypt_get_key_status_arg contains a 40-byte key specifier, 24 reserved input bytes,
        // and 64 output bytes. The identifier is an input reference from the verified v2 policy.
        const ulong getKeyStatus = 0xc080661a;
        Span<byte> bytes = stackalloc byte[128];
        bytes.Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 2); // FSCRYPT_KEY_SPEC_TYPE_IDENTIFIER
        identifier.CopyTo(bytes[8..24]);
        ct.ThrowIfCancellationRequested();
        int error;
        fixed (byte* data = bytes)
            error = Ioctl((int)file.DangerousGetHandle(), getKeyStatus, data) == 0 ? 0 : Marshal.GetLastPInvokeError();
        ct.ThrowIfCancellationRequested();
        return error == 0 ? ParseLinuxFscryptKeyStatus(bytes) : ObservedFact<LinuxFscryptKeyStatus>.Unavailable(
            LinuxMetadataFailure(error), FactScope.Volume, FscryptKeySource, RecordsMsg.KeyStatusQueryFailedText(error));
    }

    internal static ObservedFact<LinuxFscryptKeyStatus> ParseLinuxFscryptKeyStatus(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 128)
            return ObservedFact<LinuxFscryptKeyStatus>.Unavailable(FactState.Failed, FactScope.Volume, FscryptKeySource, RecordsMsg.KeyStatusIncompleteText);
        uint status = BinaryPrimitives.ReadUInt32LittleEndian(bytes[64..]);
        return status is >= 1 and <= 3
            ? ObservedFact<LinuxFscryptKeyStatus>.Known((LinuxFscryptKeyStatus)status, FactScope.Volume, FscryptKeySource)
            : ObservedFact<LinuxFscryptKeyStatus>.Unavailable(FactState.Unsupported, FactScope.Volume, FscryptKeySource, RecordsMsg.KeyStatusUnknownText);
    }

    private static FileDetailsReport AddLinuxFscrypt(FileDetailsReport report, SafeFileHandle? file,
        FactState openState, LocalizedText? openReason, CancellationToken ct)
    {
        Span<byte> policyBytes = stackalloc byte[8 + 24];
        var policy = file is null ? FscryptUnavailable(openState, openReason!) : ReadLinuxFscrypt(file, policyBytes, ct);
        if (policy.State == FactState.Known && report.Summary.FileEncryption is { State: FactState.Known } flag && flag.Value != policy.Value.HasValue)
            policy = FscryptUnavailable(FactState.Changed, RecordsMsg.PolicyAndFlagDisagreeText("statx"));

        var state = policy.State == FactState.Known ? policy.Value.HasValue ? RecordsMsg.PolicyPresentText : RecordsMsg.NoPolicyOnObjectText : policy.State.DisplayName();
        var fields = new List<InspectionField>
        {
            (RecordsMsg.StatusText, state),
            (RecordsMsg.ScopeText, report.Summary.Kind == FileObjectKind.Directory ? RecordsMsg.DirectoryPolicyScopeText : RecordsMsg.RegularFileScopeText),
            (RecordsMsg.SourceText, policy.Source),
        };
        if (policy.Value is { } value)
        {
            fields.Add((RecordsMsg.PolicyVersionText, ReportValues.Plain(value.Version)));
            fields.Add((RecordsMsg.ContentModeText, FscryptMode(value.ContentsMode)));
            fields.Add((RecordsMsg.FilenameModeText, FscryptMode(value.FilenamesMode)));
            fields.Add((RecordsMsg.PolicyFlagsText, ReportValues.Code($"0x{value.Flags:X2}")));
            if (value.Version == 2 && file is not null)
            {
                var key = ReadLinuxFscryptKeyStatus(file, policyBytes[16..32], ct);
                fields.Add((RecordsMsg.FilesystemKeyringText, key.Describe(status => status switch
                {
                    LinuxFscryptKeyStatus.Present => RecordsMsg.PolicyKeyPresentText,
                    LinuxFscryptKeyStatus.Absent => RecordsMsg.PolicyKeyAbsentText,
                    _ => RecordsMsg.PolicyKeyRemovalIncompleteText,
                })));
                fields.Add((RecordsMsg.KeyStatusSourceText, key.Source));
            }
            else fields.Add((RecordsMsg.FilesystemKeyringText, RecordsMsg.KeyringNotInspectedForVersion1Text));
        }
        var limit = RecordsMsg.ItemAccessDependsOnPermissionsText;
        var section = new InspectionSection(RecordsMsg.FscryptPolicyText("fscrypt"), fields) { Lines = policy.Reason is { } reason ? [reason, limit] : [limit] };
        return report with { Technical = report.Technical with { Sections = [.. report.Technical.Sections, section] } };
    }

    private static LocalizedText FscryptMode(byte mode) =>
        FscryptModeName(mode) is { } name ? ReportValues.Code(name) : RecordsMsg.UnrecognizedModeText(mode);

    /// <summary>What the kernel's documentation calls a mode of encryption, or null for one that is not known.</summary>
    [FormatIdentifiers]
    private static string? FscryptModeName(byte mode) => mode switch
    {
        1 => "AES-256-XTS",
        4 => "AES-256-CTS",
        5 => "AES-128-CBC",
        6 => "AES-128-CTS",
        7 => "SM4-XTS",
        8 => "SM4-CTS",
        9 => "Adiantum",
        10 => "AES-256-HCTR2",
        _ => null,
    };
}
