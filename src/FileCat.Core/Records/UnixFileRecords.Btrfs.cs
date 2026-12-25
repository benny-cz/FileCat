using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Records;

public sealed unsafe partial class UnixFileRecords
{
    private static LocalizedText BtrfsSubvolumeSource => RecordsMsg.CallOnHeldObjectText("BTRFS_IOC_INO_LOOKUP");
    private static LocalizedText BtrfsCompressionSource => RecordsMsg.PropertyOnHeldInodeText("btrfs.compression");

    private static bool IsHeldBtrfs(int held, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte* filesystem = stackalloc byte[256];
        bool btrfs = DetailsFstatfs(held, filesystem) == 0 && (uint)*(nint*)filesystem == 0x9123683e; // BTRFS_SUPER_MAGIC
        ct.ThrowIfCancellationRequested();
        return btrfs;
    }

    private static ObservedFact<ulong> ReadBtrfsSubvolume(SafeFileHandle file, CancellationToken ct)
    {
        const ulong lookup = 0xd0009412; // BTRFS_IOC_INO_LOOKUP: the generic encoding, the same on x64 and ARM64.
        Span<byte> request = stackalloc byte[4096];
        request.Clear();
        // With treeid=0 and objectid=BTRFS_FIRST_FREE_OBJECTID, the ioctl returns
        // the containing subvolume ID without resolving a pathname or requiring privilege.
        BinaryPrimitives.WriteUInt64LittleEndian(request[8..], 256);
        ct.ThrowIfCancellationRequested();
        int error;
        fixed (byte* data = request)
            error = Ioctl((int)file.DangerousGetHandle(), lookup, data) == 0 ? 0 : Marshal.GetLastPInvokeError();
        ct.ThrowIfCancellationRequested();
        if (error != 0)
            return ObservedFact<ulong>.Unavailable(LinuxMetadataFailure(error), FactScope.Dataset, BtrfsSubvolumeSource,
                RecordsMsg.SubvolumeQueryFailedText(error));
        ulong id = BinaryPrimitives.ReadUInt64LittleEndian(request);
        return id != 0 && request[16] == 0
            ? ObservedFact<ulong>.Known(id, FactScope.Dataset, BtrfsSubvolumeSource)
            : ObservedFact<ulong>.Unavailable(FactState.Failed, FactScope.Dataset, BtrfsSubvolumeSource,
                RecordsMsg.NoSubvolumeIdText);
    }

    private static ObservedFact<LocalizedText?> ReadBtrfsCompression(SafeFileHandle file, FactScope scope, CancellationToken ct)
    {
        // This is the kernel's fixed compression property. Supplementary attributes and file contents stay unexamined.
        Span<byte> bytes = stackalloc byte[16];
        ct.ThrowIfCancellationRequested();
        nint length;
        int error;
        fixed (byte* data = bytes)
        {
            length = LinuxDetailsFGetXattr((int)file.DangerousGetHandle(), "btrfs.compression", data, (nuint)bytes.Length);
            error = length < 0 ? Marshal.GetLastPInvokeError() : 0;
        }
        ct.ThrowIfCancellationRequested();
        if (error == 61 || length == 0) // ENODATA or the default property value.
            return ObservedFact<LocalizedText?>.Known(null, scope, BtrfsCompressionSource);
        if (error == 34 || length > bytes.Length) // ERANGE
            return ObservedFact<LocalizedText?>.Unavailable(FactState.Partial, scope, BtrfsCompressionSource,
                RecordsMsg.CompressionPropertyTooLongText(bytes.Length));
        if (error != 0)
            return ObservedFact<LocalizedText?>.Unavailable(LinuxMetadataFailure(error), scope, BtrfsCompressionSource,
                RecordsMsg.CompressionPropertyQueryFailedText(error));
        return ParseBtrfsCompression(bytes[..(int)length], scope);
    }

    internal static ObservedFact<LocalizedText?> ParseBtrfsCompression(ReadOnlySpan<byte> bytes, FactScope scope)
    {
        var policy = Encoding.ASCII.GetString(bytes) switch
        {
            "zlib" => ReportValues.Code("zlib"),
            "lzo" => ReportValues.Code("lzo"),
            "zstd" => ReportValues.Code("zstd"),
            "no" or "none" => RecordsMsg.DisabledByInodePropertyText,
            _ => null,
        };
        return policy is not null
            ? ObservedFact<LocalizedText?>.Known(policy, scope, BtrfsCompressionSource)
            : ObservedFact<LocalizedText?>.Unavailable(FactState.Unsupported, scope, BtrfsCompressionSource,
                RecordsMsg.CompressionPropertyUnknownText);
    }

    internal static FileDetailsReport AddLinuxBtrfs(FileDetailsReport report, SafeFileHandle? file, FactState state,
        LocalizedText? reason, CancellationToken ct)
    {
        bool directory = report.Summary.Kind == FileObjectKind.Directory;
        FactScope scope = directory ? FactScope.DirectoryPolicy : FactScope.Entry;
        var subvolume = file is null
            ? ObservedFact<ulong>.Unavailable(state, FactScope.Dataset, BtrfsSubvolumeSource, reason!)
            : ReadBtrfsSubvolume(file, ct);
        var compression = file is null
            ? ObservedFact<LocalizedText?>.Unavailable(state, scope, BtrfsCompressionSource, reason!)
            : ReadBtrfsCompression(file, scope, ct);
        var lines = new List<LocalizedText> { RecordsMsg.ExtentCompressionNotAssessedText };
        if (subvolume.Reason is { } subvolumeReason) lines.Add(subvolumeReason);
        if (compression.Reason is { } compressionReason && compressionReason != subvolume.Reason) lines.Add(compressionReason);
        var section = new InspectionSection(RecordsMsg.BtrfsPropertiesText,
        [
            (RecordsMsg.ContainingSubvolumeIdText, subvolume.State == FactState.Known ? ReportValues.Code(subvolume.Value.ToString(CultureInfo.InvariantCulture)) : subvolume.State.DisplayName()),
            (RecordsMsg.SubvolumeSourceText, subvolume.Source),
            (RecordsMsg.CompressionPolicyText, compression.State == FactState.Known ? compression.Value ?? RecordsMsg.NoExplicitInodePropertyText : compression.State.DisplayName()),
            (RecordsMsg.PolicyScopeText, directory ? RecordsMsg.DirectoryPolicyForNewEntriesText : RecordsMsg.RegularFileInodePolicyText),
            (RecordsMsg.PolicySourceText, compression.Source),
        ]) { Lines = lines };
        return report with { Technical = report.Technical with { Sections = [.. report.Technical.Sections, section] } };
    }
}
