using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>What Windows keeps about a file in one number (winnt.h, FILE_ATTRIBUTE_…).</summary>
internal enum WindowsAttribute : uint
{
    ReadOnly = 0x0000_0001,
    Hidden = 0x0000_0002,
    System = 0x0000_0004,
    Directory = 0x0000_0010,
    Archive = 0x0000_0020,
    Device = 0x0000_0040,
    Normal = 0x0000_0080,
    Temporary = 0x0000_0100,
    Sparse = 0x0000_0200,
    ReparsePoint = 0x0000_0400,
    Compressed = 0x0000_0800,
    Offline = 0x0000_1000,
    NotContentIndexed = 0x0000_2000,
    Encrypted = 0x0000_4000,
    IntegrityStream = 0x0000_8000,
    Virtual = 0x0001_0000,
    NoScrubData = 0x0002_0000,
    RecallOnOpen = 0x0004_0000,
    Pinned = 0x0008_0000,
    Unpinned = 0x0010_0000,
    RecallOnDataAccess = 0x0040_0000,
    StrictlySequential = 0x2000_0000,
}

/// <summary>How file-system records read as text (D-56): full-precision times, attribute and reparse names, IDs, and bytes.</summary>
public static class RecordText
{
    private static readonly DateTime GregorianStart = new(1582, 10, 15, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// A FILETIME with all seven decimals, as NTFS keeps it ("2026-09-30 10:00:01.1234567 UTC"): whole-second times and
    /// times that differ below a second are what timestamp checks look at.
    /// </summary>
    public static LocalizedText Time(long fileTime)
    {
        if (fileTime == 0) return RecordsMsg.TimeNotSetText;
        if (fileTime < 0 || fileTime > DateTime.MaxValue.ToFileTimeUtc()) return RecordsMsg.InvalidTimeText($"0x{fileTime:X16}");
        return Time(DateTime.FromFileTimeUtc(fileTime));
    }

    /// <summary>A UTC time with all seven decimals. It is written the same in every language.</summary>
    public static LocalizedText Time(DateTime utc) => ReportValues.Code(utc.ToString("yyyy-MM-dd HH:mm:ss.fffffff 'UTC'", CultureInfo.InvariantCulture));

    /// <summary>A FILETIME to the second, UTC implied (for tables whose header says so): "2026-09-30 10:00:01".</summary>
    public static LocalizedText TimeSeconds(long fileTime) =>
        ReportValues.Code(ToUtc(fileTime) is { } t ? t.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "—");

    /// <summary>The time as a DateTime, or null when it is not set or not a valid time.</summary>
    public static DateTime? ToUtc(long fileTime) =>
        fileTime > 0 && fileTime <= DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(fileTime) : null;

    /// <summary>Whether a FILETIME lies exactly on a second (its 100-nanosecond part is zero).</summary>
    public static bool IsWholeSecond(long fileTime) => fileTime > 0 && fileTime % 10_000_000 == 0;

    /// <summary>A size to the byte and, from 1 KiB on, in a larger unit too ("1,536 bytes (1.5 KiB)").</summary>
    public static LocalizedText Bytes(long bytes) => bytes < 1024 ? Exact(bytes) : RecordsMsg.BytesAndUnitsText(bytes, bytes);

    /// <summary>A size in its largest unit ("32.0 MiB"), for sizes where the exact count says nothing more.</summary>
    public static LocalizedText Short(long bytes) => bytes < 1024 ? Exact(bytes) : LocalizedText.Of(MessageArg.Size(bytes, SizeStyle.Binary));

    private static LocalizedText Exact(long bytes) => LocalizedText.Of(MessageArg.Size(bytes, SizeStyle.Exact));

    /// <summary>Windows file attributes, every bit named ("0x00000021: read-only, archive").</summary>
    public static LocalizedText Attributes(uint attributes) => AttributeWords(attributes, Enum.GetValues<WindowsAttribute>(), []);

    /// <summary>The names alone ("read-only, hidden"), as a step of an administrator plan lists them; null when there are none.</summary>
    public static LocalizedText? AttributeNames(FileAttributes attributes)
    {
        LocalizedText[] names = [.. Enum.GetValues<WindowsAttribute>().Where(a => ((uint)attributes & (uint)a) != 0).Select(RecordsMsg.WindowsAttributeNameText)];
        return names.Length == 0 ? null : Fmt.List(names, ListKind.Plain);
    }

    /// <summary>
    /// The attribute bits NTFS keeps in $STANDARD_INFORMATION and $FILE_NAME: the Windows ones, and in $FILE_NAME the
    /// bits that say the item is a folder (it has a file-name index) or has another index.
    /// </summary>
    public static LocalizedText NtfsAttributes(uint attributes) => AttributeWords(attributes,
        [.. Enum.GetValues<WindowsAttribute>().Where(a => a is not (WindowsAttribute.RecallOnOpen or WindowsAttribute.StrictlySequential))],
        [(0x0004_0000, RecordsMsg.HasExtendedAttributesText), (0x1000_0000, RecordsMsg.FolderHasFileNameIndexText), (0x2000_0000, RecordsMsg.HasViewIndexText)]);

    private static LocalizedText AttributeWords(uint attributes, WindowsAttribute[] names, ReadOnlySpan<(uint Flag, LocalizedText Text)> others)
    {
        var parts = new List<LocalizedText>();
        uint known = 0;
        foreach (var name in names)
        {
            known |= (uint)name;
            if ((attributes & (uint)name) != 0) parts.Add(RecordsMsg.WindowsAttributeNameText(name));
        }
        foreach (var (flag, text) in others)
        {
            known |= flag;
            if ((attributes & flag) != 0) parts.Add(text);
        }
        if ((attributes & ~known) != 0) parts.Add(RecordsMsg.UnknownBitsText($"0x{attributes & ~known:X}"));
        return Fmt.LabelValue(ReportValues.Code($"0x{attributes:X8}"), parts.Count == 0 ? InspectMsg.NoneText : Fmt.List(parts, ListKind.Plain));
    }

    /// <summary>What a reparse tag is. Microsoft's own are named; others show as their number.</summary>
    public static LocalizedText ReparseTag(uint tag)
    {
        var name = TagMeaning(tag) ?? RecordsMsg.TagFileCatDoesNotKnowText;
        var bits = new List<LocalizedText> { (tag & 0x8000_0000) != 0 ? ReportValues.Code("Microsoft") : RecordsMsg.ThirdPartyTagText };
        if ((tag & 0x2000_0000) != 0) bits.Add(RecordsMsg.NameSurrogateText);
        if ((tag & 0x1000_0000) != 0) bits.Add(RecordsMsg.CanBeFolderText);
        return Fmt.Parts(ReparsePresentation.TagName(tag) is { } constant
            ? RecordsMsg.TagNameAndConstantText($"0x{tag:X8}", name, constant)
            : RecordsMsg.TagAndNameText($"0x{tag:X8}", name), Fmt.List(bits, ListKind.Plain));
    }

    private static LocalizedText? TagMeaning(uint tag) => tag switch
    {
        0xA000_0003 => RecordsMsg.JunctionOrVolumeMountText,
        0xA000_000C => RecordsMsg.SymbolicLinkText,
        0xC000_0004 => RecordsMsg.HierarchicalStorageHsmText,
        0x8000_0006 => RecordsMsg.HierarchicalStorageHsm2Text,
        0x8000_0007 => RecordsMsg.SingleInstanceStorageSisText,
        0x8000_0008 => RecordsMsg.WimImageMountText,
        0x8000_0009 => RecordsMsg.ClusterSharedVolumeText,
        0x8000_000A => ReportValues.Code("DFS"),
        0x8000_0012 => ReportValues.Code("DFS Replication"),
        0x8000_0013 => RecordsMsg.DataDeduplicationText,
        0x8000_0014 => RecordsMsg.LinkOrSpecialFileMadeOverNfsText,
        0x8000_0015 => RecordsMsg.PlaceholderOfWindows81OneDriveText,
        0x8000_0017 => RecordsMsg.WindowsOverlayFilterText,
        0x8000_0018 => ReportValues.Code("Windows Container Isolation"),
        0x9000_1018 => RecordsMsg.WindowsContainerIsolationLayerText,
        0xA000_0019 => RecordsMsg.GlobalReparsePointText,
        0x8000_001B => RecordsMsg.AppExecutionAliasText,
        0x9000_001C => RecordsMsg.ProjectedFileSystemPlaceholderText,
        0xA000_001D => RecordsMsg.WslSymbolicLinkText,
        0x8000_001E => ReportValues.Code("Azure File Sync"),
        0xA000_001F => RecordsMsg.WindowsContainerIsolationTombstoneText,
        0x8000_0020 => RecordsMsg.UnhandledTagText,
        0x8000_0021 => ReportValues.Code("OneDrive"),
        0xA000_0022 => RecordsMsg.ProjectedFileSystemTombstoneText,
        0x8000_0023 => RecordsMsg.UnixDomainSocketText,
        0x8000_0024 => RecordsMsg.WslFifoText,
        0x8000_0025 => RecordsMsg.WslCharacterDeviceText,
        0x8000_0026 => RecordsMsg.WslBlockDeviceText,
        0xA000_0027 => RecordsMsg.WindowsContainerIsolationLinkText,
        0xA000_1027 => RecordsMsg.WindowsContainerIsolationLinkText,
        0xA000_0028 => RecordsMsg.DatalessCimText,
        0x9000_0027 => RecordsMsg.AzureFileSyncFolderText,
        0x8000_0005 => RecordsMsg.DriveExtenderText,
        0x8000_000B => RecordsMsg.FilterManagerTestHarnessText,
        0xA000_0010 => RecordsMsg.IisCacheText,
        0xC000_0014 => RecordsMsg.AppxStreamUnusedText,
        0x8000_0016 => RecordsMsg.DynamicFileFilterText,
        _ => (tag & 0xFFFF_0FFF) == 0x9000_001A ? RecordsMsg.CloudFilesPlaceholderText : null,
    };

    /// <summary>What a reparse point's data says, for the tags whose layout is known; null for the others.</summary>
    public static LocalizedText? ReparseTarget(uint tag, ReadOnlySpan<byte> data) => ReparseTarget(ReparsePayloadReader.ParseData(tag, data));

    public static LocalizedText? ReparseTarget(ReparsePayload payload)
    {
        if (payload.State != ReparsePayloadState.Known) return null;
        if (payload.Link is { } link)
        {
            var path = new PathValue(link.PrintName.Length > 0 ? link.PrintName : link.SubstituteName, PathSyntax.Windows);
            return link.Relative ? RecordsMsg.RelativeLinkTargetText(path) : LocalizedText.Of(MessageArg.Path(path, int.MaxValue));
        }
        if (payload.Alias is { } alias)
        {
            var named = Fmt.Parts(alias.Package.Length > 0 ? RecordsMsg.AppPackageText(alias.Package) : null,
                alias.AppId.Length > 0 ? RecordsMsg.AppInPackageText(alias.AppId) : null,
                alias.Executable.Length > 0 ? RecordsMsg.AppRunsText(alias.Executable) : null);
            return named.IsEmpty ? null : named;
        }
        if (payload.Wof is { Provider: 2, Algorithm: { } algorithm })
            return algorithm > 3 ? RecordsMsg.CompressedWithUnknownAlgorithmText(algorithm)
                : RecordsMsg.CompressedByFileProviderText(algorithm switch { 0 => "XPRESS4K", 1 => "LZX", 2 => "XPRESS8K", _ => "XPRESS16K" });
        if (payload.Wof is { Provider: 1 }) return RecordsMsg.BackedByWimImageText;
        return payload.WslTarget is { } target ? LocalizedText.Of(MessageArg.Path(new PathValue(target, PathSyntax.Slash), int.MaxValue)) : null;
    }

    /// <summary>
    /// A version-1 GUID's time and node: Windows gives objects version-1 IDs (UuidCreateSequential) for link tracking, so
    /// a birth object ID says when its ID was made, and on which network card, unless the node is random.
    /// </summary>
    public static LocalizedText? GuidOrigin(Guid guid)
    {
        Span<byte> b = stackalloc byte[16];
        guid.TryWriteBytes(b);
        int version = BinaryPrimitives.ReadUInt16LittleEndian(b[6..]) >> 12;
        if (version != 1 || b[8] >> 6 != 2) return null;
        ulong ticks = (ulong)(BinaryPrimitives.ReadUInt16LittleEndian(b[6..]) & 0x0FFF) << 48
                      | (ulong)BinaryPrimitives.ReadUInt16LittleEndian(b[4..]) << 32
                      | BinaryPrimitives.ReadUInt32LittleEndian(b);
        if (ticks > (ulong)(DateTime.MaxValue - GregorianStart).Ticks) return null;
        var made = GregorianStart.AddTicks((long)ticks);
        string node = string.Join(":", b[10..].ToArray().Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));
        bool random = (b[10] & 1) != 0;
        return random ? RecordsMsg.GuidMadeWithRandomNodeText(Time(made), node) : RecordsMsg.GuidMadeOnComputerText(Time(made), node);
    }

    /// <summary>
    /// A value the system gave (a mount's path) as one line of a report: control, format and line or paragraph separator
    /// characters, which could break the line or reorder what it shows, are written as backslash-u and their code (as
    /// the file list writes them in names). Everything else is kept, so an ordinary path reads as findmnt shows it.
    /// </summary>
    public static string Visible(string value)
    {
        StringBuilder? shown = null;
        for (int at = 0; at < value.Length;)
        {
            int code;
            int width;
            if (Rune.TryGetRuneAt(value, at, out var rune))
            {
                (code, width) = (rune.Value, rune.Utf16SequenceLength);
                if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
                {
                    shown?.Append(value, at, width);
                    at += width;
                    continue;
                }
            }
            else (code, width) = (value[at], 1); // half a surrogate pair
            shown ??= new StringBuilder(value.Length + 8).Append(value, 0, at);
            shown.Append((char)92).Append(code > 0xFFFF ? 'U' : 'u')
                .Append(code.ToString(code > 0xFFFF ? "X8" : "X4", CultureInfo.InvariantCulture));
            at += width;
        }
        return shown?.ToString() ?? value;
    }

    /// <summary>What <see cref="Visible"/> writes, as a report's value.</summary>
    public static LocalizedText Shown(string value) => ReportValues.Outside(Visible(value));

    /// <summary>Text broken at spaces into lines of a report: the first starts with <paramref name="first"/> ("• "), the others line up with it.</summary>
    public static List<LocalizedText> Wrap(LocalizedText text, int width = 110, string first = "") => Fmt.Wrapped(text, width, first);

    /// <summary>Up to <paramref name="max"/> bytes as hex and text lines ("0000  4D 5A 90 00 …  MZ..").</summary>
    public static IReadOnlyList<LocalizedText> HexLines(ReadOnlySpan<byte> data, int max = 256)
    {
        var lines = new List<LocalizedText>();
        int shown = Math.Min(data.Length, max);
        for (int at = 0; at < shown; at += 16)
        {
            var row = data.Slice(at, Math.Min(16, shown - at));
            var sb = new StringBuilder();
            sb.Append(at.ToString("X4", CultureInfo.InvariantCulture)).Append("  ");
            for (int i = 0; i < 16; i++) sb.Append(i < row.Length ? row[i].ToString("X2", CultureInfo.InvariantCulture) + " " : "   ");
            sb.Append(' ');
            foreach (byte x in row) sb.Append(x is >= 0x20 and < 0x7F ? (char)x : '.');
            lines.Add(ReportValues.Code(sb.ToString().TrimEnd()));
        }
        if (data.Length > shown) lines.Add(RecordsMsg.MoreBytesText(data.Length - shown));
        return lines;
    }
}
