using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Records;

public sealed unsafe partial class UnixFileRecords
{
    private const int StoredLinkLimit = 16 * 1024;
    [Technical]
    private const string MountTable = "/proc/self/mountinfo";
    private static readonly UTF8Encoding StoredLinkEncoding = new(false, true);

    public FileDetailsSnapshot ReadSummary(string path, CancellationToken ct) => ReadDetails(path, fullReport: false, ct).Summary;

    public FileDetailsReport ReadFull(string path, FileDetailsPolicy policy, CancellationToken ct)
    {
        if (policy != FileDetailsPolicy.MetadataOnly) throw Fault.New<NotSupportedException>(RecordsMsg.DetailsMetadataOnlyText);
        return ReadDetails(path, fullReport: true, ct);
    }

    private FileDetailsReport ReadDetails(string path, bool fullReport, CancellationToken ct)
    {
        if (!IsSupported) throw new PlatformNotSupportedException();
        FileSystem.PathUtil.RefuseAmbiguousUnixName(path);
        ct.ThrowIfCancellationRequested();
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsLinux() ? LinuxDetails(full, fullReport, ct)
            : MacDetailsWithoutMaterialization(full, ct, () => MacDetails(full, fullReport, ct));
    }

    private static FileDetailsReport LinuxDetails(string path, bool fullReport, CancellationToken ct)
    {
        int noFollow = LinuxOpenFlags.Current.NoFollow;
        ct.ThrowIfCancellationRequested();
        // O_PATH pins even symlinks/special nodes without a data open or device/FIFO activation.
        int fd = Open(path, 0x200000 | 0x80000 | noFollow);
        if (fd < 0) throw Error(path);
        try
        {
            ct.ThrowIfCancellationRequested();
            byte* bytes = stackalloc byte[256];
            new Span<byte>(bytes, 256).Clear();
            int status = Statx(fd, "", 0x1000 | 0x100 | 0x800, 0xFFF | 0x1000, bytes);
            ct.ThrowIfCancellationRequested();
            if (status != 0) throw Error(path);
            var fields = new ReadOnlySpan<byte>(bytes, 256);
            var report = ParseLinuxDetails(path, fields);
            var fileSystem = ReadLinuxDetailsFileSystem(fd, fields, noFollow, fullReport, ct, out var zfsMount, out var mount);
            string? format = fileSystem.State == FactState.Known ? fileSystem.Value : null;
            bool ext = format is "ext2" or "ext3" or "ext4";
            report = report with { Summary = report.Summary with { FileSystem = fileSystem } };
            if (mount is not null)
            {
                bool mountRoot = IsLinuxMountRoot(BinaryPrimitives.ReadUInt64LittleEndian(fields[8..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(fields[56..]), path, mount);
                report = AddLinuxMount(report, mount, mountRoot, fullReport, fileSystem.Source);
            }
            if (ext)
            {
                var snapshot = report.Summary;
                // Ext-family statx reflects the historical c flag even though the filesystem implements no file compression.
                var compression = ObservedFact<bool>.Unavailable(FactState.Unsupported, FactScope.Entry, snapshot.Compression.Source,
                    RecordsMsg.ExtKeepsNoFileCompressionText);
                report = report with { Summary = snapshot with { Compression = compression, CompressionLabel = RecordsMsg.FileCompressionText } };
            }
            if (report.Summary.Kind == FileObjectKind.SymbolicLink)
            {
                byte[] buffer = new byte[StoredLinkLimit];
                ct.ThrowIfCancellationRequested();
                nint count;
                fixed (byte* data = buffer) count = ReadLinkAt(fd, "", data, (nuint)buffer.Length);
                int error = count < 0 ? Marshal.GetLastPInvokeError() : 0;
                ct.ThrowIfCancellationRequested();
                var target = DecodeStoredLinkTarget(buffer, count, error, RecordsMsg.CallOnHeldDescriptorText("readlinkat", "O_PATH"));
                report = report with { Summary = report.Summary with { Target = target } };
            }
            if (report.Summary is { Kind: FileObjectKind.File or FileObjectKind.Directory,
                    Identity: { State: FactState.Known, Value: { } identity } } summary)
            {
                bool x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
                // The inode-flag, case-folding and Btrfs queries use the generic ioctl encodings and layouts, qualified with
                // native fixtures on x64 and ARM64. fscrypt, file capabilities and ZFS are qualified on x64 only.
                bool flagQueries = x64 || RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
                bool extInodeFlags = flagQueries && ext;
                bool btrfs = fullReport && flagQueries && format == "btrfs";
                bool fileExtents = fullReport && summary.Kind == FileObjectKind.File;
                if (fullReport && x64 && zfsMount is not null)
                    report = AddLinuxZfsDataset(report, fd, zfsMount, ct);
                if (extInodeFlags || btrfs || fileExtents)
                {
                    var (file, state, reason) = OpenLinuxMetadataDescriptor(fd, identity, summary.Kind, ct);
                    using var descriptor = file;
                    if (extInodeFlags)
                    {
                        var flags = ReadLinuxExtInodeFlags(file, state, reason, format!, ct);
                        report = AddLinuxExtInodeFlags(report, flags, format!, fullReport);
                        if (fullReport && format == "ext4")
                        {
                            if (x64)
                                report = AddLinuxFscrypt(report, file, state, reason, ct);
                            if (summary.Kind == FileObjectKind.Directory)
                                report = AddExt4DirectoryNamespace(report, flags);
                        }
                    }
                    if (btrfs)
                        report = AddLinuxBtrfs(report, file, state, reason, ct);
                    if (fileExtents)
                    {
                        if (x64 && format == "ext4")
                            report = AddLinuxFileCapabilities(report, file, state, reason, ct);
                        report = AddLinuxExtents(report, file is null ? FiemapUnavailable(state, reason!) : ReadLinuxExtents(file, ct));
                    }
                }
            }
            return report;
        }
        finally { Close(fd); }
    }

    /// <summary>
    /// The held item's file-system type from its mount's mountinfo line, matched by statx's mount ID and device. A known
    /// type comes with that line (<paramref name="mount"/>), for the Volume section and the source root.
    /// </summary>
    private static ObservedFact<string> ReadLinuxDetailsFileSystem(int held, ReadOnlySpan<byte> statx, int noFollow, bool fullReport,
        CancellationToken ct, out LinuxZfsMount? zfsMount, out LinuxMount? mount)
    {
        zfsMount = null;
        mount = null;
        var source = RecordsMsg.CallOnDescriptorAndFileText("statx", "O_PATH", new PathValue(MountTable, PathSyntax.Slash));
        ObservedFact<string> Unavailable(FactState state, LocalizedText reason) => ObservedFact<string>.Unavailable(state, FactScope.Volume, source, reason);
        ulong mountId = BinaryPrimitives.ReadUInt64LittleEndian(statx[144..]);
        if ((BinaryPrimitives.ReadUInt32LittleEndian(statx) & 0x1000) == 0 || mountId == 0)
            return Unavailable(FactState.Unsupported, RecordsMsg.NoMountIdText("statx"));
        byte[] id = Encoding.ASCII.GetBytes(mountId.ToString(CultureInfo.InvariantCulture));
        string device = string.Create(CultureInfo.InvariantCulture,
            $"{BinaryPrimitives.ReadUInt32LittleEndian(statx[136..])}:{BinaryPrimitives.ReadUInt32LittleEndian(statx[140..])}");
        try
        {
            ct.ThrowIfCancellationRequested();
            int fd = Open(MountTable, 0x80000 | 0x800 | 0x100 | noFollow); // O_CLOEXEC | O_NONBLOCK | O_NOCTTY | O_NOFOLLOW
            if (fd < 0) throw Error(MountTable);
            using var handle = new SafeFileHandle((nint)fd, ownsHandle: true);
            ct.ThrowIfCancellationRequested();
            byte* filesystem = stackalloc byte[256];
            bool procfs = DetailsFstatfs(fd, filesystem) == 0 && *(nint*)filesystem == 0x9fa0; // PROC_SUPER_MAGIC
            ct.ThrowIfCancellationRequested();
            if (!procfs) return Unavailable(FactState.Unsupported, RecordsMsg.MountTableNotOnProcfsText);
            using var input = new FileStream(handle, FileAccess.Read, bufferSize: 1);
            const int limit = 1 << 20;
            byte[] data = new byte[64 << 10];
            int count = 0;
            while (count <= limit)
            {
                ct.ThrowIfCancellationRequested();
                if (count == data.Length) Array.Resize(ref data, Math.Min(data.Length * 4, limit + 1));
                int read = input.Read(data, count, Math.Min(64 << 10, data.Length - count));
                if (read == 0) break;
                count += read;
            }
            ct.ThrowIfCancellationRequested();
            if (count > limit) return Unavailable(FactState.Partial, RecordsMsg.MountTableTooLongText(limit));
            string? type = null;
            LinuxZfsMount? matchedZfsMount = null;
            LinuxMount? matchedMount = null;
            bool btrfsSubvolume = false;
            ReadOnlySpan<byte> table = data.AsSpan(0, count);
            foreach (var range in table.Split((byte)'\n'))
            {
                ct.ThrowIfCancellationRequested();
                var row = table[range];
                int firstSpace = row.IndexOf((byte)' ');
                if (firstSpace < 0 || !row[..firstSpace].SequenceEqual(id)) continue;
                string[] columns = Encoding.UTF8.GetString(row).Split(' ');
                int separator = Array.IndexOf(columns, "-");
                if (type is not null || separator < 6 || separator + 4 != columns.Length ||
                    string.IsNullOrEmpty(columns[separator + 1]))
                    return Unavailable(FactState.Changed, RecordsMsg.MountRecordNotUniqueText);
                type = columns[separator + 1];
                matchedMount = ParseLinuxMount(columns);
                if (fullReport && type == "zfs") matchedZfsMount = ParseLinuxZfsMount(columns[separator + 2], columns[separator + 3]);
                if (columns[2] == device) continue;
                // Btrfs can report an anonymous device number for a subvolume within the same mount ID.
                // Independently verify the filesystem on the held object before qualifying that case.
                if (type != "btrfs" || !IsHeldBtrfs(held, ct))
                    return Unavailable(FactState.Changed, RecordsMsg.MountRecordDidNotMatchText);
                btrfsSubvolume = true;
            }
            zfsMount = matchedZfsMount;
            mount = matchedMount;
            return type is null ? Unavailable(FactState.Partial, RecordsMsg.MountNotVisibleText)
                : ObservedFact<string>.Known(type, FactScope.Volume, btrfsSubvolume ? RecordsMsg.SourceAndCallOnSubvolumeText(source, "fstatfs") : source);
        }
        catch (UnauthorizedAccessException) { return Unavailable(FactState.Denied, RecordsMsg.MountTableDeniedText); }
        catch (IOException) { return Unavailable(FactState.Failed, RecordsMsg.MountTableNotReadText); }
    }

    internal static FileDetailsReport ParseLinuxDetails(string path, ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 256) throw Fault.New<InvalidDataException>(RecordsMsg.StatxResultTruncatedText("statx"));
        uint mask = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        uint mode = BinaryPrimitives.ReadUInt16LittleEndian(bytes[28..]);
        ulong attrs = BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]), supported = BinaryPrimitives.ReadUInt64LittleEndian(bytes[56..]);
        var source = RecordsMsg.CallOnDescriptorText("statx", "O_PATH");
        ObservedFact<T> Field<T>(uint bit, T value, FactScope scope) => (mask & bit) != 0
            ? ObservedFact<T>.Known(value, scope, source)
            : ObservedFact<T>.Unavailable(FactState.Unsupported, scope, source, RecordsMsg.StatxMaskWithoutFieldText("statx"));
        ObservedFact<bool> Flag(ulong bit) => (supported & bit) != 0
            ? ObservedFact<bool>.Known((attrs & bit) != 0, FactScope.Entry, Fmt.Parts(source, RecordsMsg.RecordedAttributeFlagText))
            : ObservedFact<bool>.Unavailable(FactState.Unsupported, FactScope.Entry, source, RecordsMsg.AttributeMaskWithoutFlagText);
        // Whom the kernel cannot name in this user namespace it gives as 65534, "nobody", which is no account's own ID here.
        ObservedFact<uint> Account(uint bit, uint id) => id == 65534 && Platform.FlatpakSandbox.IsActive
            ? ObservedFact<uint>.Unavailable(FactState.Unsupported, FactScope.Entry, source, UnixOwnership.SandboxReason)
            : Field(bit, id, FactScope.Entry);
        ulong rawSize = BinaryPrimitives.ReadUInt64LittleEndian(bytes[40..]), blocks = BinaryPrimitives.ReadUInt64LittleEndian(bytes[48..]);
        FileObjectKind kind = (mask & 1) == 0 ? FileObjectKind.Unknown : KindFromMode(mode);
        var snapshot = new FileDetailsSnapshot(path, DateTimeOffset.UtcNow, Guid.NewGuid())
        {
            Kind = kind,
            Identity = Field(0x100, LinuxIdentity(bytes), FactScope.Entry),
            LogicalSize = (mask & 0x200) == 0 ? Field(0x200, 0L, FactScope.Entry)
                : rawSize <= long.MaxValue ? Field(0x200, (long)rawSize, FactScope.Entry)
                : ObservedFact<long>.Unavailable(FactState.Failed, FactScope.Entry, source, RecordsMsg.SizeOverflowText),
            Allocated = (mask & 0x400) == 0 ? Field(0x400, 0L, FactScope.Entry)
                : blocks <= long.MaxValue / 512 ? Field(0x400, (long)blocks * 512, FactScope.Entry)
                : ObservedFact<long>.Unavailable(FactState.Failed, FactScope.Entry, source, RecordsMsg.AllocationOverflowText),
            LinkCount = Field(4, BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]), FactScope.Entry),
            NativeAttributes = ObservedFact<ulong>.Known(attrs & supported, FactScope.Entry, Fmt.Parts(source, RecordsMsg.SupportedMaskOnlyText)),
            UnixMode = Field(2, mode & 0xFFF, FactScope.Entry),
            Owner = Account(8, BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..])),
            Group = Account(0x10, BinaryPrimitives.ReadUInt32LittleEndian(bytes[24..])),
            Compression = Flag(4), FileEncryption = Flag(0x800),
            Restrictions = LinuxRestrictionFlags(attrs, supported, kind, source),
            Notes = [RecordsMsg.AllocationIsReportedBlocksText,
                RecordsMsg.StatxMasksText("statx", $"0x{mask:X}", $"0x{supported:X}", $"0x{attrs:X}"),
                RecordsMsg.FilesystemPoliciesNotQueriedText]
        };
        return FileDetailsReport.Metadata(snapshot, new InspectionSection(RecordsMsg.NativeMetadataOfText("statx"),
            [(RecordsMsg.ReturnedMaskText, ReportValues.Hex(mask)), (RecordsMsg.AttributeSupportMaskText, ReportValues.Hex(supported)), (RecordsMsg.RawAttributesText, ReportValues.Hex(attrs))]));
    }

    private static ObservedFact<LocalizedText> LinuxRestrictionFlags(ulong attributes, ulong supported, FileObjectKind kind, LocalizedText source)
    {
        const ulong immutable = 0x10, append = 0x20, noDump = 0x40, verity = 0x10_0000;
        ulong applicable = immutable | append | noDump;
        if (kind == FileObjectKind.File) applicable |= verity;
        ulong returned = supported & applicable;
        if (returned == 0)
            return ObservedFact<LocalizedText>.Unavailable(FactState.Unsupported, FactScope.Entry, source, RecordsMsg.NoSupportedRestrictionFlagText("statx"));

        ulong flags = attributes & returned;
        var descriptions = new List<LocalizedText?>();
        if ((flags & immutable) != 0) descriptions.Add(RecordsMsg.ImmutableFlagSetText);
        if ((flags & append) != 0) descriptions.Add(RecordsMsg.AppendOnlyFlagSetText);
        if ((flags & noDump) != 0) descriptions.Add(RecordsMsg.NoDumpFlagSetText);
        if ((flags & verity) != 0) descriptions.Add(RecordsMsg.VerityEnabledText("fs-verity"));
        return ObservedFact<LocalizedText>.Known(descriptions.Count == 0 ? RecordsMsg.NoRestrictionFlagSetText : Fmt.Sentences([.. descriptions]),
            FactScope.Entry, source);
    }

    private static DetailsIdentity LinuxIdentity(ReadOnlySpan<byte> bytes) => new(
        $"{BinaryPrimitives.ReadUInt32LittleEndian(bytes[136..])}:{BinaryPrimitives.ReadUInt32LittleEndian(bytes[140..])}",
        BinaryPrimitives.ReadUInt64LittleEndian(bytes[32..]).ToString());

    internal static FileObjectKind KindFromMode(uint mode) => (mode & TypeMask) switch
    {
        0x8000 => FileObjectKind.File, 0x4000 => FileObjectKind.Directory, 0xA000 => FileObjectKind.SymbolicLink,
        0x1000 => FileObjectKind.Fifo, 0xC000 => FileObjectKind.Socket, 0x2000 => FileObjectKind.CharacterDevice,
        0x6000 => FileObjectKind.BlockDevice, _ => FileObjectKind.Unknown,
    };

    private static FileDetailsReport MacDetails(string path, bool fullReport, CancellationToken ct)
    {
        byte[] fields = ReadMacDetailsFields(path, ct);
        var report = ParseMacDetails(path, fields);
        if (report.Summary.NativeAttributes is { State: FactState.Known } attributes &&
            (attributes.Value & MacMaterializationPolicy.DatalessFlag) != 0)
            return report with { Summary = report.Summary with
            {
                Notes = report.Summary.Notes.Add(RecordsMsg.DatalessItemShowsCachedMetadataText),
            } };
        if (report.Summary.Kind == FileObjectKind.SymbolicLink)
        {
            var target = ReadMacStoredTarget(path, report.Summary.Identity, fields, ct);
            report = report with { Summary = report.Summary with { Target = target } };
        }
        if (fullReport && report.Summary is
            {
                Kind: FileObjectKind.File or FileObjectKind.Directory or FileObjectKind.SymbolicLink,
                Identity.State: FactState.Known,
                NativeAttributes.State: FactState.Known,
            })
        {
            report = AddMacVolumeDetails(report, fields, ct);
        }
        return report;
    }

    internal static FileDetailsReport MacDetailsWithoutMaterialization(string path, CancellationToken ct, Func<FileDetailsReport> read) =>
        MacMaterializationPolicy.Run(ct, read, (failure, reason) => FileDetailsReport.Metadata(new(path, DateTimeOffset.UtcNow, Guid.NewGuid())
        {
            Identity = ObservedFact<DetailsIdentity>.Unavailable(failure switch
            {
                MacMaterializationPolicy.Failure.WouldMaterialize => FactState.NotInspected,
                MacMaterializationPolicy.Failure.RestoreFailed => FactState.Failed,
                _ => FactState.Unsupported,
            }, FactScope.Entry, RecordsMsg.MacMetadataWithoutMaterializationText, reason),
            Notes = [reason],
        }));

    private static byte[] ReadMacDetailsFields(string path, CancellationToken ct, bool apfsSharing = false)
    {
        // A separate summary request: no entry count, resource fork, clone statistics, ACL or xattr values.
        const uint Common = 0x80000000 | 0x2 | 0x8 | 0x200 | 0x400 | 0x800 | 0x1000 | 0x8000 | 0x10000 | 0x20000 | 0x40000 | 0x2000000;
        byte* list = stackalloc byte[24];
        new Span<byte>(list, 24).Clear();
        *(ushort*)list = 5;
        *(uint*)(list + 4) = Common;
        *(uint*)(list + 16) = 7; // link count, total size and allocation (all forks); returned mask determines validity
        if (apfsSharing) *(uint*)(list + 20) = 0x308; // ATTR_CMNEXT_PRIVATESIZE | ATTR_CMNEXT_CLONEID | ATTR_CMNEXT_EXT_FLAGS
        byte[] buffer = new byte[256];
        ct.ThrowIfCancellationRequested();
        int status;
        ulong options = 1 | 8 | (apfsSharing ? 0x20UL /* FSOPT_ATTR_CMN_EXTENDED */ : 0);
        fixed (byte* data = buffer) status = GetAttrList(path, list, data, (nuint)buffer.Length, options);
        ct.ThrowIfCancellationRequested();
        if (status != 0) throw Error(path);
        return buffer;
    }

    private static ObservedFact<FileSystem.StoredLinkTarget> ReadMacStoredTarget(string path, ObservedFact<DetailsIdentity> identity,
        ReadOnlySpan<byte> before, CancellationToken ct)
    {
        var source = RecordsMsg.DarwinReadlinkWithSamplesText;
        ObservedFact<FileSystem.StoredLinkTarget> Unavailable(FactState state, LocalizedText reason) =>
            ObservedFact<FileSystem.StoredLinkTarget>.Unavailable(state, FactScope.Entry, source, reason);
        if (identity.State != FactState.Known || !HasMacIdentityTimestamps(before))
            return Unavailable(FactState.Partial, RecordsMsg.FirstLinkSampleIncompleteText);

        byte[] buffer = new byte[StoredLinkLimit];
        ct.ThrowIfCancellationRequested();
        nint count;
        fixed (byte* data = buffer) count = MacReadLink(path, data, (nuint)buffer.Length);
        int error = count < 0 ? Marshal.GetLastPInvokeError() : 0;
        ct.ThrowIfCancellationRequested();
        var target = DecodeStoredLinkTarget(buffer, count, error, source);
        if (target.State != FactState.Known) return target;

        try
        {
            byte[] after = ReadMacDetailsFields(path, ct);
            var current = ParseMacDetails(path, after).Summary;
            if (current.Kind is not (FileObjectKind.SymbolicLink or FileObjectKind.Unknown))
                return Unavailable(FactState.Changed, RecordsMsg.NoLongerSymbolicLinkText);
            if (current.Kind == FileObjectKind.Unknown || current.Identity.State != FactState.Known || !HasMacIdentityTimestamps(after))
                return Unavailable(FactState.Partial, RecordsMsg.SecondLinkSampleIncompleteText);
            if (identity.Value != current.Identity.Value || !before.Slice(32, 16).SequenceEqual(after.AsSpan(32, 16)) ||
                !before.Slice(64, 16).SequenceEqual(after.AsSpan(64, 16)))
                return Unavailable(FactState.Changed, RecordsMsg.LinkChangedDuringReadText);
            return target;
        }
        catch (FileNotFoundException) { return Unavailable(FactState.Changed, RecordsMsg.LinkDisappearedDuringReadText); }
        catch (UnauthorizedAccessException) { return Unavailable(FactState.Denied, RecordsMsg.LinkNotSampledAgainText); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return Unavailable(FactState.Failed, RecordsMsg.SecondLinkSampleFailedText); }
    }

    internal static bool HasMacIdentityTimestamps(ReadOnlySpan<byte> fields)
    {
        // Creation and change times occupy bytes 32–47 and 64–79 of the packed result.
        const uint timestamps = 0x200 | 0x800; // ATTR_CMN_CRTIME | ATTR_CMN_CHGTIME
        return BinaryPrimitives.ReadUInt32LittleEndian(fields) >= 80 &&
            (BinaryPrimitives.ReadUInt32LittleEndian(fields[4..]) & timestamps) == timestamps;
    }

    private static ObservedFact<FileSystem.StoredLinkTarget> DecodeStoredLinkTarget(byte[] buffer, nint count, int error, LocalizedText source)
    {
        ObservedFact<FileSystem.StoredLinkTarget> Unavailable(FactState state, LocalizedText reason) =>
            ObservedFact<FileSystem.StoredLinkTarget>.Unavailable(state, FactScope.Entry, source, reason);
        if (count < 0) return error switch
        {
            1 or 13 => Unavailable(FactState.Denied, RecordsMsg.StoredTargetDeniedText),
            2 or 20 or 22 => Unavailable(FactState.Changed, RecordsMsg.LinkNotReadAsObservedText),
            _ => Unavailable(FactState.Failed, RecordsMsg.StoredTargetNotReadText),
        };
        if (count == 0 || count >= buffer.Length)
            return Unavailable(FactState.Partial, RecordsMsg.StoredTargetEmptyOrTooLongText(buffer.Length));
        try
        {
            string target = StoredLinkEncoding.GetString(buffer.AsSpan(0, (int)count));
            return ObservedFact<FileSystem.StoredLinkTarget>.Known(new(target, "", !target.StartsWith('/')), FactScope.Entry, source);
        }
        catch (DecoderFallbackException) { return Unavailable(FactState.Unsupported, RecordsMsg.StoredTargetNotUtf8Text); }
    }

    internal static FileDetailsReport ParseMacDetails(string path, ReadOnlySpan<byte> bytes)
    {
        // Packed ABI: length, returned attribute_set_t, device, type, four timespecs, uid/gid/mode/flags,
        // file ID, then file link count and all-fork total/allocation. Every scalar needs both mask and slot.
        if (bytes.Length < 24) throw Fault.New<InvalidDataException>(RecordsMsg.GetattrlistHeaderTruncatedText);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (length > bytes.Length || length < 24) throw Fault.New<InvalidDataException>(RecordsMsg.GetattrlistLengthInvalidText);
        bytes = bytes[..(int)length];
        uint common = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]), files = BinaryPrimitives.ReadUInt32LittleEndian(bytes[16..]);
        var source = ReportValues.Code("getattrlist(FSOPT_NOFOLLOW | FSOPT_PACK_INVAL_ATTRS)");
        ObservedFact<T> Field<T>(uint mask, uint bit, bool slot, T value, FactScope scope) => slot && (mask & bit) != 0
            ? ObservedFact<T>.Known(value, scope, source)
            : ObservedFact<T>.Unavailable((mask & bit) != 0 ? FactState.Failed : FactState.Unsupported, scope, source, RecordsMsg.MissingMaskOrSlotText);
        uint device = bytes.Length >= 28 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[24..]) : 0;
        uint type = bytes.Length >= 32 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[28..]) : 0;
        uint owner = bytes.Length >= 100 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[96..]) : 0;
        uint group = bytes.Length >= 104 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[100..]) : 0;
        uint mode = bytes.Length >= 108 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[104..]) : 0;
        uint flags = bytes.Length >= 112 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[108..]) : 0;
        ulong id = bytes.Length >= 120 ? BinaryPrimitives.ReadUInt64LittleEndian(bytes[112..]) : 0;
        uint links = bytes.Length >= 124 ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[120..]) : 0;
        long size = bytes.Length >= 132 ? BinaryPrimitives.ReadInt64LittleEndian(bytes[124..]) : -1;
        long allocated = bytes.Length >= 140 ? BinaryPrimitives.ReadInt64LittleEndian(bytes[132..]) : -1;
        var snapshot = new FileDetailsSnapshot(path, DateTimeOffset.UtcNow, Guid.NewGuid())
        {
            Kind = (common & 8) == 0 || bytes.Length < 32 ? FileObjectKind.Unknown : type switch
            { 1 => FileObjectKind.File, 2 => FileObjectKind.Directory, 3 => FileObjectKind.BlockDevice, 4 => FileObjectKind.CharacterDevice, 5 => FileObjectKind.SymbolicLink, 6 => FileObjectKind.Socket, 7 => FileObjectKind.Fifo, _ => FileObjectKind.Unknown },
            Identity = Field(common, 0x2000000, bytes.Length >= 120 && (common & 2) != 0, new DetailsIdentity(device.ToString(), id.ToString()), FactScope.Entry),
            NativeAttributes = Field(common, 0x40000, bytes.Length >= 112, (ulong)flags, FactScope.Entry),
            LogicalSize = Field(files, 2, size >= 0 && bytes.Length >= 132, size, FactScope.AllForks),
            Allocated = Field(files, 4, allocated >= 0 && bytes.Length >= 140, allocated, FactScope.AllForks),
            LinkCount = Field(files, 1, bytes.Length >= 124, links, FactScope.Entry),
            UnixMode = Field(common, 0x20000, bytes.Length >= 108, mode & 0xFFF, FactScope.Entry),
            Owner = Field(common, 0x8000, bytes.Length >= 100, owner, FactScope.Entry),
            Group = Field(common, 0x10000, bytes.Length >= 104, group, FactScope.Entry),
            Compression = Field(common, 0x40000, bytes.Length >= 112, (flags & 0x20) != 0, FactScope.Entry),
            CompressionLabel = RecordsMsg.CompressedRepresentationFlagText,
            Restrictions = Field(common, 0x40000, bytes.Length >= 112, ChflagsText(flags), FactScope.Entry),
            Notes = [RecordsMsg.CompressionIsRecordedBsdFlagText,
                RecordsMsg.SummaryExcludesCountsText]
        };
        return FileDetailsReport.Metadata(snapshot, new InspectionSection(RecordsMsg.NativeMetadataOfText("getattrlist"),
            [(RecordsMsg.ReturnedCommonMaskText, ReportValues.Hex(common)), (RecordsMsg.ReturnedFileMaskText, ReportValues.Hex(files)), (RecordsMsg.PackedLengthText, ReportValues.Plain(length))]));
    }

    [LibraryImport("libc", EntryPoint = "readlinkat", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint ReadLinkAt(int fd, string path, byte* buffer, nuint size);

    [LibraryImport("libc", EntryPoint = "readlink", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint MacReadLink(string path, byte* buffer, nuint size);
}
