using System.Buffers.Binary;
using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using FileCat.Core.HiddenData;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Platform.Windows.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Platform.Windows;

public sealed unsafe partial class WindowsHiddenData
{
    public HiddenInventory ReadInventory(string path, HiddenInventoryRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var file = OpenForEas(path, 0x80 | 0x100000 | (request.IncludeEaValues ? FileReadEa : 0));
        ct.ThrowIfCancellationRequested();
        uint attributes = Elevation.NtFile.GetBasic(file).FileAttributes;
        ct.ThrowIfCancellationRequested();
        if ((attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0 || (attributes & 0x400000) != 0)
            return HiddenInventory.Unavailable(path, HiddenInventoryState.Unsupported, Windows2Msg.MetadataOnlyInventoryPathNotQualifiedText);
        var backing = WindowsStorageBacking.Query(file, ct);
        if (backing.External != false) return HiddenInventory.Unavailable(path, HiddenInventoryState.Unsupported,
            backing.External == true ? Windows2Msg.ExternallyBackedObjectText(backing.Provider ?? 0)
                : Fmt.Sentences(Windows2Msg.ExternalBackingUnknownText, backing.Reason));
        var identity = ProtectedHexFile.Identity(file);
        ct.ThrowIfCancellationRequested();
        var streams = ReadStreamInventory(file, ct);
        var items = streams.Items;
        var categories = ImmutableArray.CreateBuilder<HiddenCategoryInventory>();
        categories.Add(new(HiddenKind.Stream, streams.State, streams.Items.Length, Windows2Msg.HeldObjectMainStreamExcludedText, streams.Problem));
        bool acquired = false;
        if (request.IncludeEaValues)
        {
            var eas = ReadEaInventory(file, ct);
            acquired = eas.Acquired;
            (items, eas) = MergeInventoryParts(streams, eas);
            categories.Add(new(HiddenKind.NtfsAttribute, eas.State, eas.Items.Length, Windows2Msg.HeldObjectNativeEaBufferIncludesText, eas.Problem));
        }
        else categories.Add(EaSizeCategory(file));
        ct.ThrowIfCancellationRequested();
        return new(path, DateTimeOffset.UtcNow, items, categories.ToImmutable(), Windows2Msg.InventorySourceText)
        { Identity = identity, BoundToObject = true, ValueBearingQueryIssued = acquired };
    }

    /// <summary>
    /// Without admission no EA name or value is read. FileEaInformation reports only the total size of the object's EA
    /// set, so an object without EAs is complete with none, and one with EAs counts as at least one.
    /// </summary>
    private static HiddenCategoryInventory EaSizeCategory(SafeFileHandle file)
    {
        uint size = 0;
        int status = NtQueryInformationFile(file, out var io, &size, sizeof(uint), 7 /* FileEaInformation */);
        if (status < 0 || io.Information != sizeof(uint))
            return new(HiddenKind.NtfsAttribute, HiddenInventoryState.NotInspected, 0, Windows2Msg.EaQueryReturnsNamesValuesText,
                Windows2Msg.WindowsCouldNotReportSizeExtendedText);
        return size == 0
            ? new(HiddenKind.NtfsAttribute, HiddenInventoryState.Complete, 0, Windows2Msg.HeldObjectFileEaInformationReportsNoneText)
            : new(HiddenKind.NtfsAttribute, HiddenInventoryState.NotInspected, 1, Windows2Msg.HeldObjectFileEaInformationSizeOnlyText,
                Windows2Msg.FileEaInformationReportsSizeExtendedAttributesText(size));
    }

    internal sealed record InventoryPart(ImmutableArray<HiddenItem> Items, HiddenInventoryState State, LocalizedText? Problem = null, bool Acquired = false);

    internal static (ImmutableArray<HiddenItem> Items, InventoryPart Ea) MergeInventoryParts(InventoryPart streams, InventoryPart eas)
    {
        var combined = streams.Items.ToBuilder();
        int retainedBytes = streams.Items.Sum(item => item.Name.Length * 2 + 64);
        int included = 0;
        foreach (var item in eas.Items)
        {
            int cost = item.Name.Length * 2 + 64;
            if (combined.Count == HiddenInventory.MaxEntries || cost > HiddenInventory.MaxNameBytes - retainedBytes) break;
            combined.Add(item);
            retainedBytes += cost;
            included++;
        }
        if (included != eas.Items.Length)
        {
            var limit = Windows2Msg.CombinedMetadataLimitReachedText(1_024, 1L << 20);
            eas = eas with
            {
                Items = eas.Items.Take(included).ToImmutableArray(),
                State = eas.State == HiddenInventoryState.Complete ? HiddenInventoryState.Partial : eas.State,
                Problem = Fmt.Sentences(eas.Problem, limit),
            };
        }
        return (combined.ToImmutable(), eas);
    }

    internal static InventoryPart ReadStreamInventory(SafeFileHandle file, CancellationToken ct)
    {
        for (int attempt = 0, size = 64 * 1024; attempt < 3; attempt++, size *= 4)
        {
            byte[] buffer = new byte[size];
            ct.ThrowIfCancellationRequested();
            bool success;
            fixed (byte* data = buffer) success = GetInventoryInfo(file, 7 /* FileStreamInfo */, data, (uint)buffer.Length);
            int error = success ? 0 : Marshal.GetLastPInvokeError();
            ct.ThrowIfCancellationRequested();
            if (success) return ParseStreamInventory(buffer);
            // A folder without named streams has no stream record at all: the query ends at once (ERROR_HANDLE_EOF).
            if (error == 38) return new([], HiddenInventoryState.Complete);
            if (error is 122 or 234 && attempt < 2) continue;
            return new([], error is 122 or 234 ? HiddenInventoryState.Partial : error == 5 ? HiddenInventoryState.Denied : error is 1 or 50 or 87 ? HiddenInventoryState.Unsupported : HiddenInventoryState.Failed,
                error is 122 or 234 ? Windows2Msg.StreamMetadataOverAllowanceText : ErrorText.ForPeople(new System.ComponentModel.Win32Exception(error)));
        }
        throw new InvalidOperationException();
    }

    internal static InventoryPart ParseStreamInventory(ReadOnlySpan<byte> bytes)
    {
        var items = ImmutableArray.CreateBuilder<HiddenItem>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        int at = 0, retained = 0;
        while (at <= bytes.Length - 24)
        {
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]), length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(at + 4)..]);
            if ((length & 1) != 0 || length > 65532 || length > bytes.Length - at - 24 || next != 0 && (next < 24 + length || next > bytes.Length - at || (next & 7) != 0))
                return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.MalformedStreamMetadataRecordText);
            if (length == 0 && (at != 0 || next != 0))
                return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.UnnamedDefaultStreamCannotAppearWithText);
            string raw;
            try { raw = new UnicodeEncoding(false, false, true).GetString(bytes.Slice(at + 24, (int)length)); }
            catch (DecoderFallbackException) { return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.StreamNameNotValidUtf16Text); }
            long size = BinaryPrimitives.ReadInt64LittleEndian(bytes[(at + 8)..]);
            // FILE_STREAM_INFORMATION also permits an empty name for the unnamed default stream.
            if (size < 0 || length != 0 && (!raw.StartsWith(':') || !raw.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase)))
                return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.UnqualifiedStreamRecordSizeText);
            if (length != 0 && !raw.Equals("::$DATA", StringComparison.OrdinalIgnoreCase))
            {
                string name = raw[1..^6];
                if (name.Length == 0 || name.IndexOfAny(['\0', ':', '/', '\\']) >= 0 || !names.Add(name))
                    return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.AmbiguousRepeatedInvalidStreamNameText);
                if (items.Count == HiddenInventory.MaxEntries || (retained += length > int.MaxValue - 64 ? int.MaxValue : (int)length + 64) > HiddenInventory.MaxNameBytes)
                    return new(items.ToImmutable(), HiddenInventoryState.Partial, Windows2Msg.LimitEntrySizeNamesLimitReachedText(1_024, 1L << 20));
                var item = new HiddenItem(name, HiddenKind.Stream, size);
                items.Add(item with { Role = HiddenMetadataRoles.Classify(item) });
            }
            if (next == 0) return new(items.ToImmutable(), HiddenInventoryState.Complete);
            at += (int)next;
        }
        return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.TruncatedStreamMetadataText);
    }

    private static InventoryPart ReadEaInventory(SafeFileHandle file, CancellationToken ct)
    {
        byte[] buffer = new byte[128 * 1024];
        var items = ImmutableArray.CreateBuilder<HiddenItem>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        int acquired = 0;
        try
        {
            for (int call = 0; call < 8; call++)
            {
                buffer.AsSpan().Clear();
                ct.ThrowIfCancellationRequested();
                int status; IoStatusBlock io;
                fixed (byte* data = buffer) status = NtQueryEaFile(file, out io, data, (uint)buffer.Length, 0, null, 0, null, call == 0 ? (byte)1 : (byte)0);
                ct.ThrowIfCancellationRequested();
                if (status is NoEas or NoMoreEas) return new(items.ToImmutable(), HiddenInventoryState.Complete, Acquired: true);
                long got = io.Information;
                if (status < 0 && status != unchecked((int)0x80000005))
                    return new(items.ToImmutable(), status == unchecked((int)0xC0000022) ? HiddenInventoryState.Denied : HiddenInventoryState.Failed, Fmt.LabelValue(Windows2Msg.ExtendedAttributesText, ErrorText.ForPeople(new Win32Exception(RtlNtStatusToDosError(status)))), true);
                if (got <= 0 || got > buffer.Length || (acquired += (int)got) > 1024 * 1024)
                    return new(items.ToImmutable(), HiddenInventoryState.Partial, Windows2Msg.EaQueryMadeNoProgressReachedText(1L << 20), true);
                var part = ParseEaInventory(buffer.AsSpan(0, (int)got));
                foreach (var item in part.Items)
                {
                    if (!names.Add(item.Name)) return new(items.ToImmutable(), HiddenInventoryState.Changed, Windows2Msg.EaEnumerationRepeatedNameItemMayText, true);
                    if (items.Count == HiddenInventory.MaxEntries) return new(items.ToImmutable(), HiddenInventoryState.Partial, Windows2Msg.LimitEntryLimitReachedText(1_024), true);
                    items.Add(item);
                }
                if (part.State != HiddenInventoryState.Complete) return part with { Items = items.ToImmutable(), Acquired = true };
                // A successful chunk is not an exhaustion proof. Continue on this held query cursor until the
                // native terminal status; a repeated name, missing progress or exhausted budget stays incomplete.
            }
            return new(items.ToImmutable(), HiddenInventoryState.Partial, Windows2Msg.BoundedEaContinuationLimitReachedText, true);
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    internal static InventoryPart ParseEaInventory(ReadOnlySpan<byte> bytes)
    {
        var items = ImmutableArray.CreateBuilder<HiddenItem>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        int at = 0;
        while (at <= bytes.Length - 8)
        {
            uint next = BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);
            int length = bytes[at + 5], value = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(at + 6)..]);
            int record = 8 + length + 1 + value;
            if (length == 0 || record > bytes.Length - at || bytes[at + 8 + length] != 0 || bytes.Slice(at + 8, length).Contains((byte)0) ||
                next != 0 && (next < record || next > bytes.Length - at || (next & 3) != 0))
                return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.MalformedTruncatedEaMetadataRecordText, true);
            var item = new HiddenItem(Encoding.Latin1.GetString(bytes.Slice(at + 8, length)), HiddenKind.NtfsAttribute, value) { NativeFlags = bytes[at + 4] };
            if (!names.Add(item.Name)) return new(items.ToImmutable(), HiddenInventoryState.Changed, Windows2Msg.EaEnumerationRepeatedNativeNameText, true);
            items.Add(item with { Role = HiddenMetadataRoles.Classify(item) });
            if (items.Count > HiddenInventory.MaxEntries) return new(items.Take(HiddenInventory.MaxEntries).ToImmutableArray(), HiddenInventoryState.Partial, Windows2Msg.EaEntryLimitReachedText, true);
            if (next == 0) return new(items.ToImmutable(), HiddenInventoryState.Complete, Acquired: true);
            at += (int)next;
        }
        return new(items.ToImmutable(), HiddenInventoryState.Failed, Windows2Msg.TruncatedEaMetadataHeaderText, true);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetInventoryInfo(SafeFileHandle file, int infoClass, void* buffer, uint size);
}
