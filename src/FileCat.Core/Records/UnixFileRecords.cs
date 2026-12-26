using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using FileCat.Core.FileSystem;
using FileCat.Core.HiddenData;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.Records;

/// <summary>What statx says about an item (linux/stat.h, STATX_ATTR_…).</summary>
internal enum StatxAttribute : uint
{
    Compressed = 0x4,
    Immutable = 0x10,
    AppendOnly = 0x20,
    NoDump = 0x40,
    Encrypted = 0x800,
    Automount = 0x1000,
    MountRoot = 0x2000,
    Verity = 0x10_0000,
    Dax = 0x20_0000,
    WriteAtomic = 0x40_0000,
}

/// <summary>What FIEMAP says about one extent of a file (linux/fiemap.h, FIEMAP_EXTENT_…), the mark of the last one left out.</summary>
internal enum ExtentFlag : uint
{
    Unknown = 0x2,
    DelayedAllocation = 0x4,
    Encoded = 0x8,
    Encrypted = 0x80,
    NotAligned = 0x100,
    Inline = 0x200,
    TailPacked = 0x400,
    Unwritten = 0x800,
    Merged = 0x1000,
    Shared = 0x2000,
}

/// <summary>What APFS keeps about an item beside its BSD flags (sys/stat.h, EF_…).</summary>
internal enum ApfsFlag : uint
{
    MayShareBlocks = 0x1,
    NoExtendedAttributes = 0x2,
    SyncRoot = 0x4,
    Purgeable = 0x8,
    Sparse = 0x10,
    Synthetic = 0x20,
    SharesAllBlocks = 0x40,
}

/// <summary>The inode flags that lsattr shows (linux/fs.h, FS_…_FL).</summary>
internal enum InodeFlag : uint
{
    SecureDeletion = 0x1,
    Undelete = 0x2,
    Compression = 0x4,
    Synchronous = 0x8,
    Immutable = 0x10,
    AppendOnly = 0x20,
    NoDump = 0x40,
    NoAccessTime = 0x80,
    NoCompression = 0x400,
    Encryption = 0x800,
    IndexedFolder = 0x1000,
    JournalData = 0x4000,
    NoTailMerging = 0x8000,
    SynchronousFolder = 0x1_0000,
    TopOfHierarchy = 0x2_0000,
    Extents = 0x8_0000,
    Verity = 0x10_0000,
    NoCopyOnWrite = 0x80_0000,
    Dax = 0x200_0000,
    InlineData = 0x1000_0000,
    ProjectInherit = 0x2000_0000,
    CaseInsensitive = 0x4000_0000,
}

/// <summary>The BSD file flags of macOS (sys/stat.h, UF_… and SF_…).</summary>
internal enum BsdFlag : uint
{
    NoDump = 0x1,
    UserImmutable = 0x2,
    UserAppend = 0x4,
    Opaque = 0x8,
    Compressed = 0x20,
    Tracked = 0x40,
    DataVault = 0x80,
    Hidden = 0x8000,
    Archived = 0x1_0000,
    SystemImmutable = 0x2_0000,
    SystemAppend = 0x4_0000,
    Restricted = 0x8_0000,
    SystemNoUnlink = 0x10_0000,
    Firmlink = 0x80_0000,
    Dataless = 0x4000_0000,
}

/// <summary>
/// What Linux and macOS file systems record about a file or folder (D-56), read without changing it. Linux: statx
/// (birth time, attribute flags, mount), the inode flags lsattr shows, generation, project ID, extents (FIEMAP, shared
/// ones included), the mount from mountinfo, and ext4's journal summary. macOS: getattrlist (birth, added, and backup
/// times, BSD flags as chflags sets them, clones, private size, document ID, generation count). Both: every time to the
/// nanosecond with timestamp checks, and permissions in words (mode, owner, POSIX ACLs or the macOS ACL, SELinux,
/// capabilities) with the weak ones flagged.
/// </summary>
public sealed unsafe partial class UnixFileRecords : IFileRecords
{
    public bool IsSupported => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public InspectionReport Read(string path, CancellationToken ct)
    {
        if (!IsSupported) throw Fault.New<NotSupportedException>(RecordsMsg.RecordsReadOnLinuxAndMacOsText);
        string full = Path.GetFullPath(path);
        if (full.Length > 1) full = full.TrimEnd('/');
        return new Reader(full, ct).Run();
    }

    private const int TypeMask = 0xF000;

    private sealed record Times(UnixTime? Birth, UnixTime Modified, UnixTime Changed, UnixTime Accessed);

    private sealed class Reader(string path, CancellationToken ct)
    {
        private readonly List<InspectionSection> _sections = [];
        private readonly List<LocalizedText> _warnings = [];
        private int _mode;
        private uint _uid, _gid;
        private bool IsFolder => (_mode & TypeMask) == 0x4000;
        private bool IsRegular => (_mode & TypeMask) == 0x8000;

        public InspectionReport Run()
        {
            var format = OperatingSystem.IsLinux() ? Linux() : Mac();
            ct.ThrowIfCancellationRequested();
            if (HiddenData.HiddenDataSection.Of(new HiddenData.UnixHiddenData(), path) is { } hidden) _sections.Add(hidden);
            _sections.Add(Permissions());
            return new InspectionReport(format, _sections, _warnings);
        }

        // ---- Linux ------------------------------------------------------------------------------------------

        private LocalizedText Linux()
        {
            const uint Mask = 0x7FF | 0x800 /* btime */ | 0x1000 /* mount ID */ | 0x2000 /* direct I/O alignment */;
            byte* b = stackalloc byte[256];
            new Span<byte>(b, 256).Clear();
            if (Statx(-100 /* AT_FDCWD */, path, 0x100 /* AT_SYMLINK_NOFOLLOW */, Mask, b) != 0) throw Error(path);
            uint got = *(uint*)b;
            _mode = *(ushort*)(b + 28);
            _uid = *(uint*)(b + 20);
            _gid = *(uint*)(b + 24);
            ulong inode = *(ulong*)(b + 32);
            long size = (long)*(ulong*)(b + 40), blocks = (long)*(ulong*)(b + 48);
            ulong attributes = *(ulong*)(b + 8), known = *(ulong*)(b + 56);
            static UnixTime At(byte* p) => new(*(long*)p, *(uint*)(p + 8));
            var times = new Times((got & 0x800) != 0 ? At(b + 80) : null, At(b + 112), At(b + 96), At(b + 64));
            uint devMajor = *(uint*)(b + 136), devMinor = *(uint*)(b + 140);
            ulong mountId = (got & 0x1000) != 0 ? *(ulong*)(b + 144) : 0;
            var mount = mountId != 0 ? Mount(mountId) : null;

            var item = new List<InspectionField>
            {
                (RecordsMsg.PathText, ReportValues.LocalPath(path)),
                (RecordsMsg.KindText, Kind(_mode, (*(uint*)(b + 128), *(uint*)(b + 132)))),
            };
            if (mount is { } m)
            {
                item.Add((RecordsMsg.VolumeText, Fmt.Parts(ReportValues.LocalPath(m.MountPoint), ReportValues.Code(m.Type), ReportValues.Outside(m.Source))));
                if (LinuxSourceRoot(m, IsLinuxMountRoot(attributes, known, path, m)) is { } root) item.Add((RecordsMsg.SourceRootText, RecordText.Shown(root)));
            }
            item.Add((RecordsMsg.DeviceText, ReportValues.Code($"{devMajor}:{devMinor}")));
            item.Add((RecordsMsg.InodeText, ReportValues.Count(inode)));
            item.Add((RecordsMsg.HardLinksText, ReportValues.Count(*(uint*)(b + 16))));
            if ((_mode & TypeMask) == 0xA000 && Target() is { } target) item.Add((RecordsMsg.LinkToText, ReportValues.LocalPath(target)));
            var flags = Words<StatxAttribute>(attributes & known, RecordsMsg.StatxAttributeNameText);
            if (!flags.IsEmpty) item.Add((RecordsMsg.AttributesText, flags));
            var lines = new List<LocalizedText>();
            var inodeFlags = IsRegular || IsFolder ? InodeFlags(inode, mount?.Type) : null;
            if (inodeFlags is { } f)
            {
                item.Add((RecordsMsg.InodeFlagsText, f.Text));
                if (f.Generation is { } generation) item.Add((RecordsMsg.GenerationText, ReportValues.Plain(generation)));
                if (f.Project is { } project) item.Add((RecordsMsg.ProjectIdText, ReportValues.Plain(project)));
                if (f.Problem is { } problem) lines.Add(problem);
            }
            _sections.Add(new InspectionSection(RecordsMsg.ItemText, item) { Lines = lines });
            _sections.Add(TimesSection(times, RecordsMsg.LinuxKeepsFourTimesText));
            _sections.Add(ChecksSection(times));
            _sections.Add(LayoutSection(size, blocks * 512, (int)*(uint*)(b + 4), inodeFlags?.Extents));
            if (mount is { } fat && FatKind(fat.Type) is { } typed && FatSection(fat, sniff: !typed) is { } entry) _sections.Add(entry);
            if (mount is { Type: "ext4" or "ext3" or "ext2" } ext) _sections.Add(Ext4Section(ext.Type, ext.Source, path, inode, devMajor, devMinor, _warnings));
            if (mount is { } volume) _sections.Add(VolumeSection(volume));
            return RecordsMsg.FileSystemRecordOfText(mount?.Type ?? "Linux");
        }

        /// <summary>
        /// True for FAT and exFAT mount types (the kernel's, or a FUSE subtype such as "fuseblk.exfat"); false for FUSE
        /// block mounts that do not say (exfat-fuse, ntfs-3g), whose boot sector tells; null for everything else.
        /// </summary>
        private static bool? FatKind(string type) => type switch
        {
            "vfat" or "msdos" or "exfat" => true,
            "fuseblk" or "fuse" => false,
            _ when type.StartsWith("fuse", StringComparison.Ordinal) && type.EndsWith(".exfat", StringComparison.Ordinal) => true,
            _ => null,
        };

        /// <summary>
        /// The item's raw directory entry on a FAT or exFAT volume, read from its device (root only). With
        /// <paramref name="sniff"/>, the volume is first asked whether it is FAT at all (nothing is said when it is not).
        /// </summary>
        private InspectionSection? FatSection(LinuxMount mount, bool sniff)
        {
            string relative = Path.GetRelativePath(mount.MountPoint, path);
            if (relative == ".") return null;
            if (GetEuid() != 0)
                return sniff ? null : new InspectionSection(RecordsMsg.DirectoryEntryText, []) { Lines = RecordText.Wrap(RecordsMsg.RawDirectoryEntryNeedsRootText(PathValue.Local(mount.Source))) };
            int fd = Open(mount.Source, 0x80000 /* O_RDONLY | O_CLOEXEC */);
            if (fd < 0) return sniff ? null : new InspectionSection(RecordsMsg.DirectoryEntryText, []) { Lines = RecordText.Wrap(RecordsMsg.DeviceCouldNotBeOpenedErrorText(PathValue.Local(mount.Source), SystemMessage(Marshal.GetLastPInvokeError()))) };
            try
            {
                byte[] Read(long offset, int count)
                {
                    var buffer = new byte[count];
                    long got;
                    fixed (byte* b = buffer) got = PRead(fd, b, (nuint)count, offset);
                    return got <= 0 ? [] : buffer.AsSpan(0, (int)got).ToArray();
                }
                if (sniff && !FatEntries.IsFatBootSector(Read(0, 512))) return null;
                return FatEntries.Describe(Read, relative, out LocalizedText? problem) ?? new InspectionSection(RecordsMsg.DirectoryEntryText, []) { Lines = RecordText.Wrap(problem ?? RecordsMsg.EntryNotFoundText) };
            }
            finally { Close(fd); }
        }

        /// <summary>The mount with this ID in /proc/self/mountinfo, read as the details read it (<see cref="ParseLinuxMount"/>).</summary>
        private static LinuxMount? Mount(ulong id)
        {
            try
            {
                foreach (string line in File.ReadLines("/proc/self/mountinfo"))
                {
                    var fields = line.Split(' ');
                    if (fields[0] == id.ToString(CultureInfo.InvariantCulture)) return ParseLinuxMount(fields);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return null;
        }

        private sealed record InodeInfo(LocalizedText Text, uint? Generation, uint? Project, LocalizedText? Problem, List<(long Logical, long Physical, long Length, uint Flags)>? Extents);

        /// <summary>The flags lsattr shows, the generation, the project ID, and the extents, through a descriptor opened only to read.</summary>
        private InodeInfo? InodeFlags(ulong inode, string? fileSystem)
        {
            // O_RDONLY | O_NONBLOCK | O_NOCTTY | O_CLOEXEC | O_NOFOLLOW (whose value depends on the architecture).
            int noFollow = LinuxOpenFlags.Current.NoFollow;
            int fd = Open(path, 0x800 | 0x100 | 0x80000 | noFollow);
            if (fd < 0)
            {
                int errno = Marshal.GetLastPInvokeError();
                return new InodeInfo(errno == 13 ? RecordsMsg.InodeFlagsNeedPermissionText : RecordsMsg.InodeFlagsNotReadText(SystemMessage(errno)), null, null, null, null);
            }
            try
            {
                // The same inode that statx described, not something put in its place since.
                byte* check = stackalloc byte[256];
                if (Statx(fd, "", 0x1000 /* AT_EMPTY_PATH */, 0x100, check) != 0 || *(ulong*)(check + 32) != inode) return null;
                var text = RecordsMsg.InodeFlagsNotKeptText;
                int flagsValue = 0;
                if (Ioctl(fd, LinuxGetInodeFlags64, &flagsValue) == 0) text = LsattrText((uint)flagsValue, fileSystem);
                uint generation = 0;
                uint? gen = Ioctl(fd, 0x8008_7601 /* FS_IOC_GETVERSION */, &generation) == 0 ? generation : null;
                byte* xattr = stackalloc byte[28];
                new Span<byte>(xattr, 28).Clear();
                uint? project = Ioctl(fd, 0x801C_581F /* FS_IOC_FSGETXATTR */, xattr) == 0 && *(uint*)(xattr + 12) != 0 ? *(uint*)(xattr + 12) : null;
                return new InodeInfo(text, gen, project, null, IsRegular ? Fiemap(fd) : null);
            }
            finally { Close(fd); }
        }

        /// <summary>FIEMAP: the file's extents, without syncing it first (reading must change nothing).</summary>
        private List<(long, long, long, uint)>? Fiemap(int fd)
        {
            const int Count = 256, Header = 32, ExtentSize = 56;
            var extents = new List<(long, long, long, uint)>();
            var buffer = new byte[Header + Count * ExtentSize];
            ulong start = 0;
            fixed (byte* b = buffer)
            {
                while (extents.Count < 10_000)
                {
                    ct.ThrowIfCancellationRequested();
                    Array.Clear(buffer);
                    *(ulong*)b = start;
                    *(ulong*)(b + 8) = ulong.MaxValue - start;
                    *(uint*)(b + 24) = Count;
                    if (Ioctl(fd, 0xC020_660B /* FS_IOC_FIEMAP */, b) != 0) return extents.Count > 0 ? extents : null;
                    uint mapped = *(uint*)(b + 20);
                    if (mapped == 0) break;
                    bool last = false;
                    for (int i = 0; i < mapped && i < Count; i++)
                    {
                        byte* e = b + Header + i * ExtentSize;
                        long logical = (long)*(ulong*)e, physical = (long)*(ulong*)(e + 8), length = (long)*(ulong*)(e + 16);
                        uint flags = *(uint*)(e + 40);
                        extents.Add((logical, physical, length, flags));
                        last |= (flags & 1) != 0;
                        start = (ulong)(logical + length);
                    }
                    if (last || mapped < Count) break;
                }
            }
            return extents;
        }

        private InspectionSection VolumeSection(LinuxMount mount)
        {
            var fields = LinuxVolumeFields(mount);
            var children = new List<InspectionSection>();
            // ext4 (and ext3): its journal's statistics, and the file system's own counters.
            string? device = BlockDeviceName(mount.DeviceNumber);
            if (device is not null && mount.Type is "ext4" or "ext3")
            {
                // l10n: technical (a folder of the kernel's own)
                string sys = $"/sys/fs/ext4/{device}";
                string? Value([Technical] string name)
                {
                    try { return File.Exists(Path.Combine(sys, name)) ? File.ReadAllText(Path.Combine(sys, name)).Trim() : null; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
                }
                if (Value("lifetime_write_kbytes") is { } written && long.TryParse(written, out long kib)) fields.Add((RecordsMsg.WrittenInItsLifeText, RecordText.Short(kib * 1024)));
                if (Value("errors_count") is { } errors) fields.Add((RecordsMsg.ErrorsRecordedText, ReportValues.Outside(errors)));
                if (Value("first_error_time") is { } first && first != "0" && long.TryParse(first, out long firstAt))
                    fields.Add((RecordsMsg.FirstErrorText, RecordText.Time(DateTime.UnixEpoch.AddSeconds(firstAt))));
                if (Value("last_error_time") is { } lastError && lastError != "0" && long.TryParse(lastError, out long lastAt))
                    fields.Add((RecordsMsg.LastErrorText, RecordText.Time(DateTime.UnixEpoch.AddSeconds(lastAt))));
                // l10n: technical (a file of the kernel's own)
                string journal = $"/proc/fs/jbd2/{device}-8/info";
                try
                {
                    if (File.Exists(journal))
                        children.Add(new InspectionSection(RecordsMsg.JournalJbd2Text, []) { Lines = [.. File.ReadAllLines(journal).Where(l => l.Length > 0).Select(l => ReportValues.Outside(l.Trim()))] });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return new InspectionSection(RecordsMsg.VolumeText, fields) { Children = children };
        }

        /// <summary>The kernel's name of a block device ("sda1", "dm-0", "nvme0n1p2") from its major:minor.</summary>
        private static string? BlockDeviceName(string majorMinor)
        {
            try
            {
                var link = new FileInfo($"/sys/dev/block/{majorMinor}").LinkTarget;
                return link is null ? null : Path.GetFileName(link.TrimEnd('/'));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        // ---- macOS ------------------------------------------------------------------------------------------

        private LocalizedText Mac()
        {
            var st = UnixPermissions.Stat(path) ?? throw Missing(path);
            _mode = (int)st.Mode | TypeOf(path);
            _uid = st.Uid;
            _gid = st.Gid;
            var attrs = MacAttributes.Read(path, IsFolder, IsRegular) ?? throw Fault.New<IOException>(RecordsMsg.AttributesCouldNotBeReadText(PathValue.Local(path)));
            if (attrs.Mode is { } fullMode && (fullMode & TypeMask) != 0) _mode = (int)fullMode;
            var item = new List<InspectionField> { (RecordsMsg.PathText, ReportValues.LocalPath(path)), (RecordsMsg.KindText, Kind(_mode, (0, 0))) };
            var mount = UnixFiles.MountOf(path);
            if (mount is not null) item.Add((RecordsMsg.VolumeText, Fmt.Parts(ReportValues.LocalPath(mount.Name), ReportValues.Code(mount.DriveFormat))));
            if (attrs.FileId is { } id) item.Add((RecordsMsg.FileIdInodeText, ReportValues.Count(id)));
            if (attrs.ParentId is { } parent) item.Add((RecordsMsg.ParentIdText, ReportValues.Count(parent)));
            if (attrs.LinkCount is { } links) item.Add((RecordsMsg.HardLinksText, ReportValues.Count(links)));
            if ((_mode & TypeMask) == 0xA000 && Target() is { } target) item.Add((RecordsMsg.LinkToText, ReportValues.LocalPath(target)));
            if (attrs.Flags is { } bsd) item.Add((RecordsMsg.FlagsText, ChflagsText(bsd)));
            if (attrs.ExtendedFlags is { } ext && ext != 0) item.Add((ReportValues.Code("APFS"), Words<ApfsFlag>(ext, RecordsMsg.ApfsFlagNameText)));
            if (attrs.CloneId is { } clone && clone != 0) item.Add((RecordsMsg.CloneIdText, ReportValues.Code($"0x{clone:X16}")));
            if (attrs.Generation is { } generation && generation != 0) item.Add((RecordsMsg.GenerationCountText, ReportValues.Plain(generation)));
            if (attrs.DocumentId is { } document && document != 0) item.Add((RecordsMsg.DocumentIdText, ReportValues.Plain(document)));
            if (attrs.EntryCount is { } entries) item.Add((RecordsMsg.EntriesText, ReportValues.Count(entries)));
            _sections.Add(new InspectionSection(RecordsMsg.ItemText, item));
            var times = new Times(attrs.Created, attrs.Modified ?? default, attrs.Changed ?? default, attrs.Accessed ?? default);
            var timeSection = TimesSection(times, RecordsMsg.MacKeepsTimesText);
            var extra = new List<InspectionField>(timeSection.Fields);
            if (attrs.Added is { } added) extra.Add((RecordsMsg.AddedTimeText, added.Shown));
            if (attrs.Backup is { Seconds: not 0 } backup) extra.Add((RecordsMsg.BackedUpTimeText, backup.Shown));
            _sections.Add(timeSection with { Fields = extra });
            _sections.Add(ChecksSection(times));
            var layout = LayoutSection(attrs.TotalSize ?? -1, attrs.AllocatedSize ?? -1, 0, null);
            var layoutFields = new List<InspectionField>(layout.Fields);
            if (attrs.ResourceLength is > 0) layoutFields.Add((RecordsMsg.ResourceForkText, RecordText.Bytes(attrs.ResourceLength.Value)));
            if (attrs.PrivateSize is { } own && attrs.CloneId is not (null or 0)) layoutFields.Add((RecordsMsg.ItsOwnBlocksText, RecordsMsg.NotSharedWithClonesText(RecordText.Bytes(own))));
            _sections.Add(layout with { Fields = layoutFields });
            var volume = MacMountOf((_mode & TypeMask) == 0xA000 ? Path.GetDirectoryName(path) ?? path : path);
            if (volume is { Type: "msdos" or "exfat" } && MacFatSection(volume, path) is { } entry) _sections.Add(entry);
            if (volume is not null) _sections.Add(MacVolumeSection(volume));
            return RecordsMsg.FileSystemRecordOfText(mount?.DriveFormat ?? "macOS");
        }

        private static int TypeOf(string path)
        {
            var info = new FileInfo(path);
            if (info.LinkTarget is not null) return 0xA000;
            return Directory.Exists(path) ? 0x4000 : 0x8000;
        }

        // ---- Shared -----------------------------------------------------------------------------------------

        private string? Target()
        {
            try { return new FileInfo(path).LinkTarget; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        private static InspectionSection TimesSection(Times times, LocalizedText note)
        {
            var fields = new List<InspectionField>();
            if (times.Birth is { } birth) fields.Add((RecordsMsg.BirthText, birth.Shown));
            fields.Add((RecordsMsg.ModifiedTimeText, times.Modified.Shown));
            fields.Add((RecordsMsg.StatusChangedText, times.Changed.Shown));
            fields.Add((RecordsMsg.AccessedTimeText, times.Accessed.Shown));
            var offset = TimeZoneInfo.Local.GetUtcOffset(DateTime.Now);
            var zone = RecordsMsg.TimesInUtcText($"UTC{(offset < TimeSpan.Zero ? "−" : "+")}{offset:hh\\:mm}");
            return new InspectionSection(RecordsMsg.TimesText, fields) { Lines = RecordText.Wrap(Fmt.Sentences(zone, note)) };
        }

        private static InspectionSection ChecksSection(Times times)
        {
            var findings = TimestampChecks.CheckUnix(times.Birth?.Utc, times.Modified.Utc, times.Changed.Utc, times.Accessed.Utc,
                times.Modified.Nanoseconds == 0, times.Changed.Nanoseconds == 0, DateTime.UtcNow);
            var lines = new List<LocalizedText>();
            foreach (var finding in findings) lines.AddRange(RecordText.Wrap(finding.Text, 110, finding.Strong ? "⚠ " : "• "));
            if (findings.Count == 0) lines.Add(RecordsMsg.NothingUnusualInTimesText);
            return new InspectionSection(RecordsMsg.TimestampChecksText, []) { Lines = lines };
        }

        private InspectionSection LayoutSection(long size, long allocated, int blockSize, List<(long Logical, long Physical, long Length, uint Flags)>? extents)
        {
            var fields = new List<InspectionField>();
            if (!IsFolder) fields.Add((RecordsMsg.SizeText, RecordText.Bytes(size)));
            if (allocated >= 0) fields.Add((RecordsMsg.AllocatedText, RecordText.Bytes(allocated)));
            if (blockSize > 0) fields.Add((RecordsMsg.IoBlockSizeText, RecordText.Bytes(blockSize)));
            InspectionTable? table = null;
            if (extents is { Count: > 0 })
            {
                int shared = extents.Count(e => (e.Flags & 0x2000) != 0);
                fields.Add((RecordsMsg.ReturnedExtentRecordsText, shared > 0 ? RecordsMsg.ExtentRecordsSharedText(extents.Count, shared) : RecordsMsg.ExtentRecordsText(extents.Count)));
                table = new InspectionTable([RecordsMsg.OffsetInFileText, RecordsMsg.OnTheDeviceText, RecordsMsg.LengthText, RecordsMsg.FlagsText], extents.Take(200).Select(e => new[]
                {
                    ReportValues.Count(e.Logical), (e.Flags & (0x2u | 0x4u | 0x8u | 0x80u | 0x100u | 0x200u | 0x400u)) != 0 ? RecordsMsg.PhysicalLocationUnavailableText : ReportValues.Count(e.Physical),
                    ReportValues.Count(e.Length), Words<ExtentFlag>(e.Flags & ~1u, RecordsMsg.ExtentFlagNameText),
                }).ToList())
                {
                    More = extents.Count > 200 ? RecordsMsg.MoreExtentsText(extents.Count - 200) : null,
                };
            }
            else if (extents is { Count: 0 } && size > 0) fields.Add((RecordsMsg.ReturnedExtentRecordsText, RecordsMsg.NoExtentRecordsText));
            return new InspectionSection(RecordsMsg.LayoutOnDiskText, fields) { Table = table };
        }

        /// <summary>Mode, owner, group, ACLs, labels, and capabilities, with the weak permissions stated.</summary>
        private InspectionSection Permissions()
        {
            var mode = (UnixFileMode)(_mode & 0xFFF);
            char type = (_mode & TypeMask) switch { 0x4000 => 'd', 0xA000 => 'l', 0x1000 => 'p', 0x2000 => 'c', 0x6000 => 'b', 0xC000 => 's', _ => '-' };
            var fields = new List<InspectionField>
            {
                (RecordsMsg.ModeText, ReportValues.Code($"{type}{UnixPermissions.Format(mode)} ({UnixPermissions.Octal(mode)})")),
                (RecordsMsg.OwnerText, RecordsMsg.AccountAndNumberText(UnixPermissions.UserName(_uid), _uid)),
                (RecordsMsg.GroupText, RecordsMsg.AccountAndNumberText(UnixPermissions.GroupName(_gid), _gid)),
            };
            var children = new List<InspectionSection>();
            var findings = new List<RecordFinding>();
            var hidden = new UnixHiddenData();
            IReadOnlyList<HiddenItem> attributes = [];
            try { attributes = hidden.List(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            byte[]? Value([Technical] string name) => attributes.FirstOrDefault(a => a.Name == name) is { } a ? Try(() => hidden.Read(path, a, 64 * 1024)) : null;
            if (OperatingSystem.IsLinux())
            {
                var rows = new List<LocalizedText[]>();
                if (Value("system.posix_acl_access") is { } access) rows.AddRange(PosixAclRows(access, RecordsMsg.AclForThisItemText));
                if (IsFolder && Value("system.posix_acl_default") is { } defaults) rows.AddRange(PosixAclRows(defaults, RecordsMsg.AclForNewItemsText));
                if (rows.Count > 0) children.Add(new InspectionSection(RecordsMsg.AclPosixText, []) { Table = new InspectionTable([RecordsMsg.AclEntryText, RecordsMsg.AclWhoText, RecordsMsg.AclRightsText, RecordsMsg.AclForText], rows) });
                if (Value("security.selinux") is { } label) fields.Add((ReportValues.Code("SELinux"), ReportValues.Outside(Encoding.UTF8.GetString(label).TrimEnd('\0'))));
                if (Value("security.apparmor") is { } profile) fields.Add((ReportValues.Code("AppArmor"), ReportValues.Outside(Encoding.UTF8.GetString(profile).TrimEnd('\0'))));
                if (Value("security.capability") is { } caps && HiddenDataDecoder.Capabilities(caps) is { } decoded)
                {
                    fields.Add((RecordsMsg.CapabilitiesText, decoded));
                    findings.Add(new(false, RecordsMsg.RecordedExecutionCapabilitiesText(decoded)));
                }
            }
            else if (MacAcl(path) is { Count: > 0 } acl)
            {
                children.Add(new InspectionSection(RecordsMsg.AclText, [])
                {
                    Table = new InspectionTable([RecordsMsg.AclTypeText, RecordsMsg.AclWhoText, RecordsMsg.AclRightsText, RecordsMsg.FlagsText],
                        acl.Select(e => new[] { ReportValues.Code(e.Type), ReportValues.Outside(e.Who), ReportValues.Code(e.Rights), ReportValues.Code(e.Flags) }).ToList()),
                });
                foreach (var e in acl.Where(e => e.Type == "allow" && e.Who is "everyone" or "group:everyone" && e.Rights.Contains("write", StringComparison.Ordinal)))
                    findings.Add(new(true, RecordsMsg.AllowEntryForEveryoneText(e.Rights)));
            }
            Weak(findings, mode);
            var lines = new List<LocalizedText>();
            foreach (var finding in findings)
            {
                lines.AddRange(RecordText.Wrap(finding.Text, 110, finding.Strong ? "⚠ " : "• "));
                if (finding.Strong) _warnings.Add(Fmt.LabelValue(RecordsMsg.PermissionsText, finding.Text));
            }
            return new InspectionSection(RecordsMsg.SecurityText, fields) { Lines = lines, Children = children };
        }

        /// <summary>World-writable items, and programs that run with their owner's or group's rights.</summary>
        private void Weak(List<RecordFinding> findings, UnixFileMode mode)
        {
            bool otherWrite = (mode & UnixFileMode.OtherWrite) != 0;
            if (IsFolder && otherWrite)
                findings.Add((mode & UnixFileMode.StickyBit) != 0
                    ? new(false, Fmt.Sentences(RecordsMsg.OtherUserWriteBitSetText, UnixPermissions.StickyDirectoryRestriction))
                    : new(true, RecordsMsg.OtherUserWriteWithoutStickyText));
            else if (IsRegular && otherWrite)
                findings.Add(new(true, RecordsMsg.OtherUserWriteOnFileText));
            else if ((_mode & TypeMask) == 0x6000 && (mode & (UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0)
                findings.Add(new(true, RecordsMsg.OtherUserAccessOnBlockDeviceText));
            else if ((_mode & TypeMask) is 0x1000 or 0xC000 && otherWrite)
                findings.Add(new(false, RecordsMsg.OtherUserWriteOnPipeOrSocketText));
            if (IsRegular && (mode & UnixFileMode.SetUser) != 0)
            {
                bool othersWrite = (mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0;
                findings.Add(new RecordFinding(othersWrite, Fmt.Sentences(RecordsMsg.SetUserIdAttributeForText(UnixPermissions.UserName(_uid)),
                    UnixPermissions.SetIdSuppression, othersWrite ? RecordsMsg.GroupOrOtherWriteBitsSetText : null)));
            }
            if (IsRegular && (mode & UnixFileMode.SetGroup) != 0)
                findings.Add(new(false, Fmt.Sentences(RecordsMsg.SetGroupIdAttributeForText(UnixPermissions.GroupName(_gid)),
                    UnixPermissions.SetIdSuppression)));
        }

        private static T? Try<T>(Func<T> read) where T : class
        {
            try { return read(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        /// <summary>A POSIX ACL (system.posix_acl_*: version 2, then tag, permissions, and ID per entry) as table rows.</summary>
        private static IEnumerable<LocalizedText[]> PosixAclRows(byte[] value, LocalizedText target)
        {
            if (value.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(value) != 2) yield break;
            for (int at = 4; at + 8 <= value.Length; at += 8)
            {
                ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(at));
                ushort perm = BinaryPrimitives.ReadUInt16LittleEndian(value.AsSpan(at + 2));
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(value.AsSpan(at + 4));
                var (entry, who) = tag switch
                {
                    0x01 => (ReportValues.Code("user"), RecordsMsg.AclItsOwnerText),
                    0x02 => (ReportValues.Code("user"), ReportValues.Outside(UnixPermissions.UserName(id))),
                    0x04 => (ReportValues.Code("group"), RecordsMsg.AclItsGroupText),
                    0x08 => (ReportValues.Code("group"), ReportValues.Outside(UnixPermissions.GroupName(id))),
                    0x10 => (ReportValues.Code("mask"), RecordsMsg.AclMaskText),
                    0x20 => (ReportValues.Code("other"), RecordsMsg.AclEveryoneElseText),
                    _ => (RecordsMsg.AclUnknownTagText(tag), ReportValues.Plain(id)),
                };
                var rights = new List<LocalizedText>();
                if ((perm & 4) != 0) rights.Add(RecordsMsg.AclReadText);
                if ((perm & 2) != 0) rights.Add(RecordsMsg.AclWriteText);
                if ((perm & 1) != 0) rights.Add(RecordsMsg.AclExecuteText);
                yield return [entry, who, rights.Count > 0 ? Fmt.List(rights, ListKind.Plain) : InspectMsg.NoneText, target];
            }
        }
    }

    /// <summary>A Unix time to the nanosecond.</summary>
    private readonly record struct UnixTime(long Seconds, uint Nanoseconds)
    {
        public DateTime? Utc => Seconds is > -62_135_596_800 and < 253_402_300_799
            ? DateTime.UnixEpoch.AddSeconds(Seconds).AddTicks(Nanoseconds / 100) : null;

        /// <summary>The time with all nine decimals. It is written the same in every language.</summary>
        public LocalizedText Shown => Utc is { } utc
            ? ReportValues.Code(utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "." + Nanoseconds.ToString("D9", CultureInfo.InvariantCulture) + " UTC")
            : RecordsMsg.InvalidTimeSecondsText(Seconds);
    }

    private static LocalizedText Kind(int mode, (uint Major, uint Minor) device) => (mode & TypeMask) switch
    {
        0x8000 => RecordsMsg.KindFileText,
        0x4000 => RecordsMsg.KindFolderText,
        0xA000 => RecordsMsg.SymbolicLinkText,
        0x1000 => RecordsMsg.KindFifoText,
        0xC000 => RecordsMsg.KindSocketText,
        0x2000 => RecordsMsg.KindCharacterDeviceText($"{device.Major}:{device.Minor}"),
        0x6000 => RecordsMsg.KindBlockDeviceText($"{device.Major}:{device.Minor}"),
        _ => RecordsMsg.KindUnknownText($"0x{mode & TypeMask:X}"),
    };

    /// <summary>The flags that <paramref name="value"/> has, in words, and what no flag of <typeparamref name="TFlag"/> names as a number; empty when it has none.</summary>
    private static LocalizedText Words<TFlag>(ulong value, Func<TFlag, LocalizedText> name) where TFlag : struct, Enum
    {
        var parts = new List<LocalizedText>();
        ulong known = 0;
        foreach (var flag in Enum.GetValues<TFlag>())
        {
            ulong bit = Convert.ToUInt64(flag, CultureInfo.InvariantCulture);
            known |= bit;
            if ((value & bit) != 0) parts.Add(name(flag));
        }
        if ((value & ~known) != 0) parts.Add(ReportValues.Hex(value & ~known));
        return Fmt.List(parts, ListKind.Plain);
    }

    /// <summary>The letter that lsattr prints for each flag, in lsattr's order.</summary>
    private static readonly (InodeFlag Flag, char Letter)[] LsattrLetters =
    [
        (InodeFlag.SecureDeletion, 's'), (InodeFlag.Undelete, 'u'), (InodeFlag.Synchronous, 'S'), (InodeFlag.SynchronousFolder, 'D'),
        (InodeFlag.Immutable, 'i'), (InodeFlag.AppendOnly, 'a'), (InodeFlag.NoDump, 'd'), (InodeFlag.NoAccessTime, 'A'),
        (InodeFlag.Compression, 'c'), (InodeFlag.Encryption, 'E'), (InodeFlag.JournalData, 'j'), (InodeFlag.IndexedFolder, 'I'),
        (InodeFlag.NoTailMerging, 't'), (InodeFlag.TopOfHierarchy, 'T'), (InodeFlag.Extents, 'e'), (InodeFlag.NoCopyOnWrite, 'C'),
        (InodeFlag.Dax, 'x'), (InodeFlag.CaseInsensitive, 'F'), (InodeFlag.InlineData, 'N'), (InodeFlag.ProjectInherit, 'P'),
        (InodeFlag.Verity, 'V'), (InodeFlag.NoCompression, 'm'),
    ];

    /// <summary>The flags as lsattr prints them ("----i---------e-----"), then in words.</summary>
    internal static LocalizedText LsattrText(uint flags, string? fileSystem = null)
    {
        string letters = new([.. LsattrLetters.Select(a => (flags & (uint)a.Flag) != 0 ? a.Letter : '-')]);
        var words = LsattrLetters.Where(a => (flags & (uint)a.Flag) != 0).Select(a => RecordsMsg.InodeFlagNameText(a.Flag)).ToList();
        if ((flags & 7) != 0) words.Add(fileSystem is "ext2" or "ext3" or "ext4" ? RecordsMsg.FlagNotImplementedText : RecordsMsg.BehaviorNotQualifiedText);
        return Fmt.Parts(ReportValues.Code(letters), words.Count > 0 ? Fmt.List(words, ListKind.Plain) : InspectMsg.NoneText);
    }

    /// <summary>What chflags calls each flag.</summary>
    [FormatIdentifiers]
    private static readonly (BsdFlag Flag, string Name)[] ChflagsNames =
    [
        (BsdFlag.NoDump, "nodump"), (BsdFlag.UserImmutable, "uchg"), (BsdFlag.UserAppend, "uappnd"), (BsdFlag.Opaque, "opaque"),
        (BsdFlag.Compressed, "compressed"), (BsdFlag.Tracked, "tracked"), (BsdFlag.DataVault, "datavault"), (BsdFlag.Hidden, "hidden"),
        (BsdFlag.Archived, "arch"), (BsdFlag.SystemImmutable, "schg"), (BsdFlag.SystemAppend, "sappnd"), (BsdFlag.Restricted, "restricted"),
        (BsdFlag.SystemNoUnlink, "sunlnk"), (BsdFlag.Firmlink, "firmlink"), (BsdFlag.Dataless, "dataless"),
    ];

    /// <summary>BSD file flags as chflags names them, then in words.</summary>
    internal static LocalizedText ChflagsText(uint flags)
    {
        if (flags == 0) return InspectMsg.NoneText;
        string names = string.Join(",", ChflagsNames.Where(a => (flags & (uint)a.Flag) != 0).Select(a => a.Name));
        return Fmt.Parts(ReportValues.Code(names), Words<BsdFlag>(flags, RecordsMsg.BsdFlagNameText));
    }

    /// <summary>
    /// getattrlist's answer for one item (macOS): the values come packed in bit order (common, directory, file, then the
    /// extended common ones), each 4-byte aligned; FSOPT_PACK_INVAL_ATTRS keeps a slot for every one asked, and the
    /// returned set says which are valid. A value is null when the file system does not keep it.
    /// </summary>
    private sealed class MacAttributes
    {
        public UnixTime? Created, Modified, Changed, Accessed, Backup, Added;
        public uint? Flags, Generation, DocumentId, LinkCount, EntryCount, Mode;
        public ulong? FileId, ParentId, CloneId, ExtendedFlags;
        public long? TotalSize, AllocatedSize, ResourceLength, PrivateSize;

        /// <summary>With the extended attributes (clones, private size) first, then without them for systems that lack them.</summary>
        public static MacAttributes? Read(string path, bool folder, bool file) => Query(path, folder, file, extended: true) ?? Query(path, folder, file, extended: false);

        private static MacAttributes? Query(string path, bool folder, bool file, bool extended)
        {
            const uint Returned = 0x8000_0000, ObjType = 0x8, Created = 0x200, Modified = 0x400, Changed = 0x800, Accessed = 0x1000, Backup = 0x2000;
            const uint Owner = 0x8000, Group = 0x10000, AccessMask = 0x20000, Flags = 0x40000, Generation = 0x80000, Document = 0x100000;
            const uint FileId = 0x200_0000, ParentId = 0x400_0000, Added = 0x1000_0000;
            const uint EntryCount = 0x2, LinkCount = 0x1, TotalSize = 0x2, AllocSize = 0x4, ResourceLength = 0x1000;
            const uint PrivateSize = 0x8, LinkId = 0x10, CloneId = 0x100, ExtFlags = 0x200;
            uint common = Returned | ObjType | Created | Modified | Changed | Accessed | Backup | Owner | Group | AccessMask | Flags | Generation | Document | FileId | ParentId | Added;
            uint dir = folder ? EntryCount : 0;
            uint fileSet = file ? LinkCount | TotalSize | AllocSize | ResourceLength : 0;
            uint ext = extended ? PrivateSize | LinkId | CloneId | ExtFlags : 0;
            byte* list = stackalloc byte[24];
            *(ushort*)list = 5; // ATTR_BIT_MAP_COUNT
            *(ushort*)(list + 2) = 0;
            *(uint*)(list + 4) = common;
            *(uint*)(list + 8) = 0;
            *(uint*)(list + 12) = dir;
            *(uint*)(list + 16) = fileSet;
            *(uint*)(list + 20) = ext;
            var buffer = new byte[1024];
            ulong options = 0x1 /* FSOPT_NOFOLLOW */ | 0x8 /* FSOPT_PACK_INVAL_ATTRS */ | (extended ? 0x20UL /* FSOPT_ATTR_CMN_EXTENDED */ : 0);
            int result;
            try
            {
                fixed (byte* b = buffer) result = GetAttrList(path, list, b, (nuint)buffer.Length, options);
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }
            if (result != 0) return null;
            uint reported = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
            if (reported < 24 || reported > buffer.Length) throw Fault.New<InvalidDataException>(RecordsMsg.GetattrlistLengthInvalidText);
            int length = (int)reported;
            int at = 4;
            uint U32()
            {
                if (at > length - 4) throw Fault.New<InvalidDataException>(RecordsMsg.GetattrlistSlotTruncatedText);
                uint v = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(at));
                at += 4;
                return v;
            }
            ulong U64()
            {
                if (at > length - 8) throw Fault.New<InvalidDataException>(RecordsMsg.GetattrlistSlotTruncatedText);
                ulong v = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(at));
                at += 8;
                return v;
            }
            UnixTime Time()
            {
                long seconds = (long)U64();
                return new UnixTime(seconds, (uint)U64());
            }
            uint rCommon = U32();
            U32(); // volume
            uint rDir = U32(), rFile = U32(), rExt = U32();
            var a = new MacAttributes();
            U32(); // object type
            var created = Time();
            var modified = Time();
            var changed = Time();
            var accessed = Time();
            var backup = Time();
            U32(); // owner (read with stat)
            U32(); // group
            uint mode = U32(), flags = U32(), generation = U32(), document = U32();
            ulong fileId = U64(), parentId = U64();
            var added = Time();
            if ((rCommon & Created) != 0) a.Created = created;
            if ((rCommon & Modified) != 0) a.Modified = modified;
            if ((rCommon & Changed) != 0) a.Changed = changed;
            if ((rCommon & Accessed) != 0) a.Accessed = accessed;
            if ((rCommon & Backup) != 0) a.Backup = backup;
            if ((rCommon & AccessMask) != 0) a.Mode = mode;
            if ((rCommon & Flags) != 0) a.Flags = flags;
            if ((rCommon & Generation) != 0) a.Generation = generation;
            if ((rCommon & Document) != 0) a.DocumentId = document;
            if ((rCommon & FileId) != 0) a.FileId = fileId;
            if ((rCommon & ParentId) != 0) a.ParentId = parentId;
            if ((rCommon & Added) != 0) a.Added = added;
            if (folder)
            {
                uint entries = U32();
                if ((rDir & EntryCount) != 0) a.EntryCount = entries;
            }
            if (file)
            {
                uint links = U32();
                long total = (long)U64(), allocated = (long)U64(), resource = (long)U64();
                if ((rFile & LinkCount) != 0) a.LinkCount = links;
                if ((rFile & TotalSize) != 0) a.TotalSize = total;
                if ((rFile & AllocSize) != 0) a.AllocatedSize = allocated;
                if ((rFile & ResourceLength) != 0) a.ResourceLength = resource;
            }
            if (extended)
            {
                long own = (long)U64();
                U64(); // link ID
                ulong clone = U64(), extFlags = U64();
                if ((rExt & PrivateSize) != 0) a.PrivateSize = own;
                if ((rExt & CloneId) != 0) a.CloneId = clone;
                if ((rExt & ExtFlags) != 0) a.ExtendedFlags = extFlags;
            }
            return a;
        }
    }

    [LibraryImport("libc", EntryPoint = "getattrlist", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int GetAttrList(string path, void* list, void* buffer, nuint size, ulong options);

    private sealed record MacAclEntry(string Type, string Who, string Rights, string Flags);

    /// <summary>The macOS ACL as acl_to_text writes it: "user|group:UUID:name:id:allow|deny[,flags]:rights".</summary>
    private static List<MacAclEntry>? MacAcl(string path)
    {
        if (!OperatingSystem.IsMacOS()) return null;
        try
        {
            nint acl = AclGetLink(path, 0x100 /* ACL_TYPE_EXTENDED */);
            if (acl == 0) return null;
            try
            {
                nint text = AclToText(acl, out _);
                if (text == 0) return null;
                try
                {
                    var entries = new List<MacAclEntry>();
                    foreach (string line in (Marshal.PtrToStringUTF8(text) ?? "").Split('\n'))
                    {
                        var f = line.Split(':');
                        if (f.Length < 6 || f[0] is not ("user" or "group")) continue;
                        var kind = f[4].Split(',');
                        // l10n: technical (names as acl_to_text writes them)
                        string who = f[2].Length > 0 ? (f[0] == "group" ? "group:" : "") + f[2] : f[1];
                        // l10n: technical (names as acl_to_text writes them)
                        entries.Add(new MacAclEntry(kind[0], who == "group:everyone" ? "everyone" : who, f[5].Replace(",", ", ", StringComparison.Ordinal), string.Join(", ", kind.Skip(1))));
                    }
                    return entries;
                }
                finally { AclFree(text); }
            }
            finally { AclFree(acl); }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return null; }
    }

    private static Exception Error(string path)
    {
        int errno = Marshal.GetLastPInvokeError();
        string message = Marshal.GetPInvokeErrorMessage(errno);
        // l10n: technical (the system's own message)
        return errno switch
        {
            2 or 20 => Missing(path),
            1 or 13 => new UnauthorizedAccessException($"{path}: {message}"),
            _ => new IOException($"{path}: {message}", errno),
        };
    }

    private static FileNotFoundException Missing(string path)
    {
        var text = RecordsMsg.DoesNotExistText(PathValue.Local(path));
        return Fault.Attach(new FileNotFoundException(text.ToString(), path), text);
    }

    /// <summary>What the system says about an error number, in the language of the system.</summary>
    private static LocalizedText SystemMessage(int errno) => ReportValues.Outside(Marshal.GetPInvokeErrorMessage(errno));

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Statx(int directory, string path, int flags, uint mask, byte* buffer);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int fd);

    [LibraryImport("libc", EntryPoint = "pread", SetLastError = true)]
    private static partial nint PRead(int fd, byte* buffer, nuint count, long offset);

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEuid();

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Ioctl(int fd, ulong request, void* argument);

    [LibraryImport("libc", EntryPoint = "acl_get_link_np", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial nint AclGetLink(string path, int type);

    [LibraryImport("libc", EntryPoint = "acl_to_text")]
    private static partial nint AclToText(nint acl, out nint length);

    [LibraryImport("libc", EntryPoint = "acl_free")]
    private static partial int AclFree(nint item);
}
