using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>
/// What the Cloud Files API says of a placeholder (CF_PLACEHOLDER_STANDARD_INFO, D-56): how much of its data is on this
/// device, validated by its provider, and changed here; its pin and in-sync states; its file ID and its sync root's; and
/// the identity its sync provider gave it (the provider's own name for it, at most 4 KiB).
/// </summary>
public sealed record CloudPlaceholderInfo(long OnDiskDataSize, long ValidatedDataSize, long ModifiedDataSize, long PropertiesSize,
    int PinState, int InSyncState, long FileId, long SyncRootFileId, byte[] Identity)
{
    /// <summary>The bytes before the identity, and the most an identity can have (CF_PLACEHOLDER_MAX_FILE_IDENTITY_LENGTH).</summary>
    public const int FixedSize = 60, MaxIdentity = 4096;

    /// <summary>
    /// The structure as the API returned it (<paramref name="info"/>: the bytes it said it wrote), or null when it is
    /// shorter than its fixed part. An identity longer than what came with it, or than any placeholder can have, is said
    /// in <paramref name="problems"/>.
    /// </summary>
    public static CloudPlaceholderInfo? Parse(ReadOnlySpan<byte> info, List<LocalizedText> problems)
    {
        if (info.Length < FixedSize)
        {
            problems.Add(RecordsMsg.PlaceholderInformationTooShortText(info.Length, FixedSize));
            return null;
        }
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(info[56..]);
        int available = info.Length - FixedSize;
        byte[] identity = [];
        if (length > MaxIdentity)
            problems.Add(RecordsMsg.PlaceholderIdentityTooLongText(length, MaxIdentity));
        else
        {
            if (length > available) problems.Add(RecordsMsg.PlaceholderIdentityCutShortText(length, available));
            identity = info.Slice(FixedSize, (int)Math.Min(length, available)).ToArray();
        }
        return new CloudPlaceholderInfo(
            BinaryPrimitives.ReadInt64LittleEndian(info), BinaryPrimitives.ReadInt64LittleEndian(info[8..]),
            BinaryPrimitives.ReadInt64LittleEndian(info[16..]), BinaryPrimitives.ReadInt64LittleEndian(info[24..]),
            BinaryPrimitives.ReadInt32LittleEndian(info[32..]), BinaryPrimitives.ReadInt32LittleEndian(info[36..]),
            BinaryPrimitives.ReadInt64LittleEndian(info[40..]), BinaryPrimitives.ReadInt64LittleEndian(info[48..]), identity);
    }

    /// <summary>CF_PIN_STATE in words.</summary>
    public static LocalizedText PinStateText(int state) => state switch
    {
        0 => RecordsMsg.PinStateUnspecifiedText,
        1 => RecordsMsg.PinStateKeepLocallyText,
        2 => RecordsMsg.PinStateAllowRemovalText,
        3 => RecordsMsg.PinStateExcludedText,
        4 => RecordsMsg.PinStateInheritedText,
        _ => RecordsMsg.UnknownStateText(state),
    };

    /// <summary>CF_IN_SYNC_STATE in words.</summary>
    public static LocalizedText InSyncText(int state) => state switch
    {
        0 => RecordsMsg.NotInSyncText,
        1 => RecordsMsg.InSyncText,
        _ => RecordsMsg.UnknownStateText(state),
    };
}

/// <summary>
/// What the Cloud Files API says of a sync root (CF_SYNC_ROOT_STANDARD_INFO, D-56): the provider that keeps it, with its
/// version and status, and the policies it registered (how files are downloaded, how folders are filled in).
/// </summary>
public sealed record CloudSyncRootInfo(long FileId, ushort Hydration, ushort HydrationModifier, ushort Population, ushort PopulationModifier,
    uint InSyncPolicy, uint HardLinkPolicy, uint ProviderStatus, string ProviderName, string ProviderVersion, int IdentityLength)
{
    /// <summary>The bytes before the sync root's identity; the name and version are 256 UTF-16 characters each, NUL-terminated.</summary>
    public const int FixedSize = 1056;
    private const int NameAt = 28, VersionAt = 540, TextChars = 256;

    /// <summary>The structure as the API returned it, or null when it is shorter than its fixed part.</summary>
    public static CloudSyncRootInfo? Parse(ReadOnlySpan<byte> info, List<LocalizedText> problems)
    {
        if (info.Length < FixedSize)
        {
            problems.Add(RecordsMsg.SyncRootInformationTooShortText(info.Length, FixedSize));
            return null;
        }
        uint identity = BinaryPrimitives.ReadUInt32LittleEndian(info[1052..]);
        if (identity > info.Length - FixedSize)
            problems.Add(RecordsMsg.SyncRootIdentityCutShortText(identity, info.Length - FixedSize));
        return new CloudSyncRootInfo(BinaryPrimitives.ReadInt64LittleEndian(info),
            BinaryPrimitives.ReadUInt16LittleEndian(info[8..]), BinaryPrimitives.ReadUInt16LittleEndian(info[10..]),
            BinaryPrimitives.ReadUInt16LittleEndian(info[12..]), BinaryPrimitives.ReadUInt16LittleEndian(info[14..]),
            BinaryPrimitives.ReadUInt32LittleEndian(info[16..]), BinaryPrimitives.ReadUInt32LittleEndian(info[20..]),
            BinaryPrimitives.ReadUInt32LittleEndian(info[24..]), Text(info.Slice(NameAt, TextChars * 2)), Text(info.Slice(VersionAt, TextChars * 2)),
            (int)Math.Min(identity, int.MaxValue));
    }

    /// <summary>A fixed array of UTF-16 characters up to its first NUL (or all of it), control characters shown as '?'.</summary>
    private static string Text(ReadOnlySpan<byte> chars)
    {
        var text = new StringBuilder();
        for (int i = 0; i + 1 < chars.Length; i += 2)
        {
            char c = (char)BinaryPrimitives.ReadUInt16LittleEndian(chars[i..]);
            if (c == '\0') break;
            text.Append(char.IsControl(c) ? '?' : c);
        }
        return text.ToString();
    }

    /// <summary>CF_HYDRATION_POLICY: when a placeholder's data is downloaded, and what its provider allows.</summary>
    public LocalizedText HydrationText
    {
        get
        {
            var primary = Hydration switch
            {
                0 => RecordsMsg.HydrationPartialText,
                1 => RecordsMsg.HydrationProgressiveText,
                2 => RecordsMsg.HydrationFullText,
                3 => RecordsMsg.HydrationAlwaysFullText,
                _ => RecordsMsg.UnknownPolicyText(Hydration),
            };
            var modifiers = new List<LocalizedText>();
            if ((HydrationModifier & 1) != 0) modifiers.Add(RecordsMsg.DataValidatedText);
            if ((HydrationModifier & 2) != 0) modifiers.Add(RecordsMsg.StreamingAllowedText);
            if ((HydrationModifier & 4) != 0) modifiers.Add(RecordsMsg.FreedUpAutomaticallyText);
            if ((HydrationModifier & 8) != 0) modifiers.Add(RecordsMsg.FullRestartAllowedText);
            if ((HydrationModifier & ~15) != 0) modifiers.Add(RecordsMsg.UnknownModifierBitsText($"0x{HydrationModifier & ~15:X}"));
            return modifiers.Count > 0 ? Fmt.Clauses(primary, Fmt.List(modifiers, ListKind.Plain)) : primary;
        }
    }

    /// <summary>CF_POPULATION_POLICY: whether listing a folder asks the provider for its contents.</summary>
    public LocalizedText PopulationText => Population switch
    {
        0 => RecordsMsg.PopulationPartialText,
        2 => RecordsMsg.PopulationFullText,
        3 => RecordsMsg.PopulationAlwaysFullText,
        _ => RecordsMsg.UnknownPolicyText(Population),
    };

    /// <summary>CF_SYNC_PROVIDER_STATUS in words.</summary>
    public LocalizedText StatusText
    {
        get
        {
            if (ProviderStatus == 0) return RecordsMsg.ProviderNotConnectedText;
            if (ProviderStatus == 0xFFFF_FFFE) return RecordsMsg.ProviderTerminatedText;
            if (ProviderStatus == 0xFFFF_FFFF) return RecordsMsg.ProviderInErrorText;
            var work = new List<LocalizedText>();
            if ((ProviderStatus & 0x1) != 0) work.Add(RecordsMsg.ProviderIdleText);
            if ((ProviderStatus & 0x2) != 0) work.Add(RecordsMsg.ProviderListingFoldersText);
            if ((ProviderStatus & 0x4) != 0) work.Add(RecordsMsg.ProviderFetchingMetadataText);
            if ((ProviderStatus & 0x8) != 0) work.Add(RecordsMsg.ProviderFetchingContentText);
            if ((ProviderStatus & 0x10) != 0) work.Add(RecordsMsg.ProviderSyncingChangesText);
            if ((ProviderStatus & 0x20) != 0) work.Add(RecordsMsg.ProviderSyncingEverythingText);
            if ((ProviderStatus & 0x40) != 0) work.Add(RecordsMsg.ProviderOfflineText);
            return work.Count > 0 ? Fmt.List(work, ListKind.Plain) : RecordsMsg.UnknownProviderStatusText($"0x{ProviderStatus:X8}");
        }
    }
}
