using System.ComponentModel;
using System.Runtime.InteropServices;
using FileCat.Core.Inspect;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Records;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

/// <summary>
/// A Cloud Files placeholder in its file-system record (D-56): what the Cloud Files API says of it — how much of it is on
/// this device, its pin and in-sync states, its IDs, the identity its provider gave it — and of its sync root's provider
/// and policies. Requested through the metadata handle. FileCat requests no content or state mutation; provider/OS
/// network activity and side effects are not excluded by that contract.
/// </summary>
public sealed unsafe partial class WindowsFileRecords
{
    private const int CfPlaceholderInfoStandard = 1, CfSyncRootInfoStandard = 1;
    /// <summary>A sync root's identity is at most 64 KiB.</summary>
    private const int MaxSyncRootIdentity = 64 * 1024;

    /// <summary>IO_REPARSE_TAG_CLOUD and its 16 variants (0x9000?01A): a Cloud Files placeholder.</summary>
    internal static bool IsCloudTag(uint tag) => (tag & 0xFFFF_0FFF) == 0x9000_001A;

    /// <summary>
    /// What the Cloud Files API says of the placeholder a handle is open on (CfGetPlaceholderInfo, standard class), or
    /// null with why it could not say. It asks for no data, so it downloads nothing.
    /// </summary>
    internal static CloudPlaceholderInfo? PlaceholderInfo(SafeFileHandle handle, List<LocalizedText> problems, out LocalizedText? failed)
    {
        var buffer = new byte[CloudPlaceholderInfo.FixedSize + CloudPlaceholderInfo.MaxIdentity + 4];
        int result;
        uint got;
        try
        {
            fixed (byte* b = buffer) result = CfGetPlaceholderInfo(handle, CfPlaceholderInfoStandard, b, (uint)buffer.Length, out got);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            failed = WindowsMsg.CloudFilesApiMissingText("cldapi.dll");
            return null;
        }
        failed = result < 0 ? WindowsMsg.CloudFilesNotReadText(HResultText(result)) : null;
        return result < 0 ? null : CloudPlaceholderInfo.Parse(buffer.AsSpan(0, (int)Math.Min(got, (uint)buffer.Length)), problems);
    }

    /// <summary>What the Cloud Files API says of the sync root holding the item a handle is open on (CfGetSyncRootInfoByHandle), or null with why not.</summary>
    internal static CloudSyncRootInfo? SyncRootInfo(SafeFileHandle handle, List<LocalizedText> problems, out LocalizedText? failed)
    {
        var buffer = new byte[CloudSyncRootInfo.FixedSize + MaxSyncRootIdentity + 8];
        int result;
        uint got;
        try
        {
            fixed (byte* b = buffer) result = CfGetSyncRootInfoByHandle(handle, CfSyncRootInfoStandard, b, (uint)buffer.Length, out got);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            failed = WindowsMsg.CloudFilesApiMissingText("cldapi.dll");
            return null;
        }
        failed = result < 0 ? WindowsMsg.SyncRootNotReadText(HResultText(result)) : null;
        return result < 0 ? null : CloudSyncRootInfo.Parse(buffer.AsSpan(0, (int)Math.Min(got, (uint)buffer.Length)), problems);
    }

    private static LocalizedText HResultText(int result)
    {
        if ((uint)result >> 16 == 0x8007) return ErrorText.ForPeople(new Win32Exception(result & 0xFFFF)); // It says the number itself.
        return Marshal.GetExceptionForHR(result) is { } error ? WindowsMsg.SystemMessageAndNumberText(ErrorText.ForPeople(error), $"0x{result:X8}")
            : WindowsMsg.SystemCallFailedText($"0x{result:X8}");
    }
    private sealed partial class Reader
    {
        private InspectionSection? CloudSection()
        {
            if ((_attributes & 0x400) == 0 || !IsCloudTag(_reparseTag) || _remote) return null;
            var lines = Wrap(WindowsMsg.CloudPlaceholderNoteText);
            var problems = new List<LocalizedText>();
            if (PlaceholderInfo(_item, problems, out var failed) is not { } info)
                return new InspectionSection(WindowsMsg.SectionCloudPlaceholderText, []) { Lines = [.. lines, .. Wrap(failed ?? Fmt.Sentences([.. problems]))] };
            var fields = new List<InspectionField>();
            if (!_isFolder)
            {
                var part = RecordText.Bytes(info.OnDiskDataSize);
                fields.Add((WindowsMsg.FieldOnThisDeviceText, _size < 0 ? part
                    : info.OnDiskDataSize <= 0 ? WindowsMsg.CloudOnDeviceNoneText(part, RecordText.Bytes(_size))
                    : info.OnDiskDataSize >= _size ? WindowsMsg.CloudOnDeviceAllText(part, RecordText.Bytes(_size))
                    : WindowsMsg.CloudOnDevicePartText(part, RecordText.Bytes(_size))));
            }
            fields.Add((WindowsMsg.FieldValidatedText, WindowsMsg.CloudValidatedText(RecordText.Bytes(info.ValidatedDataSize))));
            var changed = RecordText.Bytes(info.ModifiedDataSize);
            fields.Add((WindowsMsg.FieldChangedHereText, info.ModifiedDataSize > 0 ? WindowsMsg.CloudNotYetSyncedText(changed) : changed));
            if (info.PropertiesSize != 0) fields.Add((WindowsMsg.FieldPropertiesText, WindowsMsg.CloudPropertiesText(RecordText.Bytes(info.PropertiesSize))));
            fields.Add((WindowsMsg.FieldPinStateText, CloudPlaceholderInfo.PinStateText(info.PinState)));
            fields.Add((WindowsMsg.FieldInSyncText, CloudPlaceholderInfo.InSyncText(info.InSyncState)));
            bool own = _id is { } id && (ulong)id == (ulong)info.FileId;
            fields.Add((WindowsMsg.FieldFileIdText, _id is null ? ReportValues.Code($"0x{info.FileId:X16}")
                : own ? WindowsMsg.CloudFileIdOwnText($"0x{info.FileId:X16}") : WindowsMsg.CloudFileIdOtherText($"0x{info.FileId:X16}", $"0x{(ulong)_id.Value:X16}")));
            string? rootPath = info.SyncRootFileId != 0 ? PathOfId((ulong)info.SyncRootFileId) : null;
            fields.Add((WindowsMsg.FieldSyncRootText, Fmt.Parts(rootPath is null ? WindowsMsg.SyncRootNotFoundText : ReportValues.LocalPath(rootPath),
                WindowsMsg.SyncRootFileIdText($"0x{info.SyncRootFileId:X16}"))));
            if (SyncRootInfo(_item, problems, out var rootFailed) is { } root)
            {
                bool versioned = root.ProviderVersion.Length > 0;
                var provider = root.ProviderName.Length > 0
                    ? versioned ? WindowsMsg.CloudProviderAndVersionText(root.ProviderName, root.ProviderVersion) : ReportValues.Outside(root.ProviderName)
                    : versioned ? WindowsMsg.CloudProviderUnnamedVersionText(root.ProviderVersion) : WindowsMsg.CloudProviderUnnamedText;
                fields.Add((WindowsMsg.FieldProviderText, Fmt.Parts(provider, root.StatusText)));
                fields.Add((WindowsMsg.FieldDownloadsText, root.HydrationText));
                fields.Add((WindowsMsg.FieldFoldersText, root.PopulationText));
            }
            else if (rootFailed is not null) problems.Add(rootFailed);
            fields.Add((WindowsMsg.FieldItsIdentityText, info.Identity.Length == 0 ? WindowsMsg.ValueNoneText : WindowsMsg.IdentityBelowText(info.Identity.Length)));
            if (!own && _id is not null) _warnings.Add(WindowsMsg.CloudIdNotItemsText(WindowsMsg.SectionNameCloudPlaceholderText));
            foreach (var problem in problems) lines.AddRange(Wrap(problem, "• "));
            if (info.Identity.Length > 0)
            {
                lines.Add(WindowsMsg.IdentityFollowsText);
                lines.AddRange(RecordText.HexLines(info.Identity, 256));
            }
            return new InspectionSection(WindowsMsg.SectionCloudPlaceholderText, fields) { Lines = lines };
        }
    }
    [LibraryImport("cldapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfGetPlaceholderInfo(SafeFileHandle handle, int infoClass, void* buffer, uint length, out uint returned);

    [LibraryImport("cldapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CfGetSyncRootInfoByHandle(SafeFileHandle handle, int infoClass, void* buffer, uint length, out uint returned);
}
