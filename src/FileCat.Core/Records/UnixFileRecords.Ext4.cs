using System.Globalization;
using System.Runtime.InteropServices;
using FileCat.Core.FileSystem;
using FileCat.Core.Inspect;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using Microsoft.Win32.SafeHandles;

namespace FileCat.Core.Records;

/// <summary>What the inode table and the kernel are compared by.</summary>
internal enum Ext4Field { Mode, Links, Owner, Group, Size, Blocks, Modified, Changed, Accessed, Born, Generation, Flags }

/// <summary>What an inode's checksum starts from, and whether the inode has room for all its 32 bits.</summary>
internal enum Ext4ChecksumBasis { SuperblockSeed, UuidSeed, SuperblockSeedLowHalf, UuidSeedLowHalf }

/// <summary>The inode flags that ext4 keeps for itself (fs/ext4/ext4.h, EXT4_…_FL).</summary>
internal enum Ext4HiddenFlag : uint
{
    Imagic = 0x2000,
    HugeFile = 0x4_0000,
    EaInode = 0x20_0000,
    Reserved = 0x8000_0000,
}

public sealed unsafe partial class UnixFileRecords
{
    private const ulong LinuxGetInodeFlags64 = 0x8008_6601; // FS_IOC_GETFLAGS

    private static ObservedFact<uint> ReadLinuxExtInodeFlags(SafeFileHandle? file, FactState descriptorState,
        LocalizedText? descriptorReason, string format, CancellationToken ct)
    {
        var source = RecordsMsg.CallOnHeldInodeText("FS_IOC_GETFLAGS", format);
        if (file is null)
            return ObservedFact<uint>.Unavailable(descriptorState, FactScope.Entry, source, descriptorReason!);
        uint flags = 0;
        ct.ThrowIfCancellationRequested();
        int error = Ioctl((int)file.DangerousGetHandle(), LinuxGetInodeFlags64, &flags) == 0 ? 0 : Marshal.GetLastPInvokeError();
        ct.ThrowIfCancellationRequested();
        return error == 0 ? ObservedFact<uint>.Known(flags, FactScope.Entry, source)
            : ObservedFact<uint>.Unavailable(LinuxMetadataFailure(error), FactScope.Entry, source, RecordsMsg.InodeFlagQueryFailedText(error));
    }

    private static FileDetailsReport AddLinuxExtInodeFlags(FileDetailsReport report, ObservedFact<uint> flags, string format,
        bool fullReport)
    {
        LocalizedText Describe(uint value) => Fmt.Parts(ReportValues.Code($"0x{value:X8}"), LsattrText(value, format));
        // Call out historical flags in the summary when they are present. The full report keeps their complete observation.
        if (flags is { State: FactState.Known, Value: var value } && (value & 7) != 0)
        {
            var summary = report.Summary;
            report = report with { Summary = summary with { Notes = summary.Notes.Add(Fmt.LabelValue(RecordsMsg.InodeFlagsOfText(format), Describe(value))) } };
        }
        if (!fullReport) return report;
        var section = new InspectionSection(RecordsMsg.InodeFlagsOfText(format), [(RecordsMsg.RecordedFlagsText, flags.Describe(Describe)), (RecordsMsg.ObservationText, flags.Source)]);
        return report with { Technical = report.Technical with { Sections = [.. report.Technical.Sections, section] } };
    }

    private static FileDetailsReport AddExt4DirectoryNamespace(FileDetailsReport report, ObservedFact<uint> flags)
    {
        const uint caseFold = 0x4000_0000; // FS_CASEFOLD_FL
        var section = new InspectionSection(RecordsMsg.Ext4DirectoryNamespaceText("ext4"), [
            (RecordsMsg.CaseFoldingText, flags.Describe(value => (value & caseFold) != 0 ? RecordsMsg.EnabledText : RecordsMsg.DisabledText)),
            (RecordsMsg.ScopeText, RecordsMsg.NameLookupInDirectoryText), (RecordsMsg.ObservationText, flags.Source)])
        {
            Lines = flags is { State: FactState.Known, Value: var value } && (value & caseFold) != 0
                ? [RecordsMsg.CaseFoldedLookupComparesNamesText, RecordsMsg.CaseFoldedLookupNeedsKeysText]
                : [],
        };
        return report with { Technical = report.Technical with { Sections = [.. report.Technical.Sections, section] } };
    }

    /// <summary>What the kernel shows of an item now: statx, and for files and folders FS_IOC_GETVERSION and FS_IOC_GETFLAGS.</summary>
    internal sealed record Ext4Live(int Mode, uint Links, uint Uid, uint Gid, ulong Size, ulong Blocks, Ext4Inode.Timestamp Modified,
        Ext4Inode.Timestamp Changed, Ext4Inode.Timestamp Accessed, Ext4Inode.Timestamp? Born, uint? Generation, uint? Flags);

    /// <summary>The inode flags ext4 shows programs (EXT4_FL_USER_VISIBLE); it keeps the others for itself.</summary>
    private const uint Ext4VisibleFlags = 0x725B_DFFF;

    /// <summary>
    /// The item's inode as an ext2, ext3, or ext4 volume keeps it in its inode table (D-56), read as root from the device
    /// the volume is mounted from, through the kernel's page cache: its checksum checked as the kernel checks it,
    /// i_version, and each field beside what the kernel shows now. Without root, one line says what root would add.
    /// </summary>
    private static InspectionSection Ext4Section(string type, string source, string path, ulong inode, uint major, uint minor, List<LocalizedText> warnings)
    {
        var title = RecordsMsg.InodeOnDiskOfText(type);
        InspectionSection Note(LocalizedText text) => new(title, []) { Lines = RecordText.Wrap(text) };
        if (GetEuid() != 0)
            return Note(RecordsMsg.InodeOnDiskNeedsRootText(PathValue.Local(source)));
        var (fd, device, reason) = OpenVolumeDevice(source, major, minor);
        if (fd < 0) return Note(reason ?? RecordsMsg.DeviceCouldNotBeOpenedText(PathValue.Local(source)));
        try
        {
            byte[] ReadVolume(long offset, int count)
            {
                var buffer = new byte[count];
                int got = 0;
                fixed (byte* b = buffer)
                    while (got < count)
                    {
                        long n = PRead(fd, b + got, (nuint)(count - got), offset + got);
                        if (n > 0) got += (int)n;
                        else if (n == 0) break;
                        // l10n: technical (the system's own message)
                        else if (Marshal.GetLastPInvokeError() != 4 /* EINTR */) throw new IOException(Marshal.GetPInvokeErrorMessage(Marshal.GetLastPInvokeError()));
                    }
                return got == count ? buffer : buffer[..got];
            }
            var first = Ext4Inode.Read(ReadVolume, inode, out LocalizedText? problem);
            if (first is null) return Note(problem ?? RecordsMsg.InodeCouldNotBeReadText);
            // A read made while the kernel rewrites the same block can catch half of the change: a checksum that does not
            // match is read once more before it is reported.
            var raw = first;
            if (first.ChecksumMatches == false || first.DescriptorChecksumMatches == false || first.SuperblockChecksumMatches == false)
                raw = Ext4Inode.Read(ReadVolume, inode, out _) ?? first;
            return Ext4Describe(title, device, raw, Ext4LiveView(path, inode), !raw.Raw.AsSpan().SequenceEqual(first.Raw), warnings);
        }
        finally { Close(fd); }
    }

    /// <summary>
    /// The block device a volume is mounted from (<paramref name="major"/>:<paramref name="minor"/>), opened only to read:
    /// mountinfo's source when it is that device, else /dev/ and the kernel's own name for it (mountinfo may say
    /// "/dev/root"). The descriptor is -1, with the reason, when neither is.
    /// </summary>
    private static (int Fd, string Device, LocalizedText? Reason) OpenVolumeDevice(string source, uint major, uint minor)
    {
        int fd = OpenBlockDevice(source, major, minor, out LocalizedText? reason);
        if (fd >= 0) return (fd, source, null);
        try
        {
            if (new FileInfo($"/sys/dev/block/{major}:{minor}").LinkTarget is { } link && "/dev/" + Path.GetFileName(link.TrimEnd('/')) is var named && named != source)
            {
                fd = OpenBlockDevice(named, major, minor, out _);
                if (fd >= 0) return (fd, named, null);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (-1, source, reason);
    }

    /// <summary><paramref name="device"/> opened only to read, when it is block device major:minor before and after it is opened; -1 with the reason when not.</summary>
    private static int OpenBlockDevice(string device, uint major, uint minor, out LocalizedText? reason)
    {
        byte* st = stackalloc byte[256];
        bool Is(int fd)
        {
            new Span<byte>(st, 256).Clear();
            int result = fd < 0 ? Statx(-100 /* AT_FDCWD */, device, 0, 0x1 /* STATX_TYPE */, st) : Statx(fd, "", 0x1000 /* AT_EMPTY_PATH */, 0x1, st);
            return result == 0 && (*(ushort*)(st + 28) & TypeMask) == 0x6000 && *(uint*)(st + 128) == major && *(uint*)(st + 132) == minor;
        }
        reason = RecordsMsg.NotTheMountedDeviceText(PathValue.Local(device), $"{major}:{minor}");
        if (!Is(-1)) return -1;
        int fd = Open(device, 0x100 | 0x80000 /* O_RDONLY | O_NOCTTY | O_CLOEXEC */);
        if (fd < 0)
        {
            reason = RecordsMsg.DeviceCouldNotBeOpenedErrorText(PathValue.Local(device), SystemMessage(Marshal.GetLastPInvokeError()));
            return -1;
        }
        if (Is(fd))
        {
            reason = null;
            return fd;
        }
        Close(fd);
        return -1;
    }

    /// <summary>What the kernel shows of the item now, or null when its path no longer leads to <paramref name="inode"/>.</summary>
    private static Ext4Live? Ext4LiveView(string path, ulong inode)
    {
        byte* b = stackalloc byte[256];
        new Span<byte>(b, 256).Clear();
        if (Statx(-100 /* AT_FDCWD */, path, 0x100 /* AT_SYMLINK_NOFOLLOW */, 0xFFF /* basic stats and birth */, b) != 0 || *(ulong*)(b + 32) != inode) return null;
        static Ext4Inode.Timestamp At(byte* p) => new(*(long*)p, *(uint*)(p + 8));
        int mode = *(ushort*)(b + 28);
        var live = new Ext4Live(mode, *(uint*)(b + 16), *(uint*)(b + 20), *(uint*)(b + 24), *(ulong*)(b + 40), *(ulong*)(b + 48),
            At(b + 112), At(b + 96), At(b + 64), (*(uint*)b & 0x800) != 0 ? At(b + 80) : null, null, null);
        if ((mode & TypeMask) is not (0x8000 or 0x4000)) return live;
        // Its generation and flags, through a descriptor opened only to read (as InodeFlags opens it).
        int fd = Open(path, 0x800 | 0x100 | 0x80000 | LinuxOpenFlags.Current.NoFollow);
        if (fd < 0) return live;
        try
        {
            if (Statx(fd, "", 0x1000 /* AT_EMPTY_PATH */, 0x100 /* STATX_INO */, b) != 0 || *(ulong*)(b + 32) != inode) return live;
            uint generation = 0, flags = 0;
            return live with
            {
                Generation = Ioctl(fd, 0x8008_7601 /* FS_IOC_GETVERSION */, &generation) == 0 ? generation : null,
                Flags = Ioctl(fd, LinuxGetInodeFlags64, &flags) == 0 ? flags : null,
            };
        }
        finally { Close(fd); }
    }

    /// <summary>
    /// The section: where the inode lies, its checksums and i_version, and each field beside what the kernel shows, with
    /// what a difference means. A table behind the kernel is said to be not yet written, not damaged.
    /// </summary>
    internal static InspectionSection Ext4Describe(LocalizedText title, string device, Ext4Inode raw, Ext4Live? live, bool changedWhileRead, List<LocalizedText> warnings)
    {
        static LocalizedText N(ulong value) => ReportValues.Count(value);
        static LocalizedText T(Ext4Inode.Timestamp t) => new UnixTime(t.Seconds, t.Nanoseconds).Shown;
        static LocalizedText Nouns(List<Ext4Field> names) => Fmt.List(names.Select(RecordsMsg.InodeFieldNounText), ListKind.And);
        static LocalizedText Fields(List<Ext4Field> names, Func<OneOrMany, LocalizedText, LocalizedText> sentence) => sentence(Count.OneOrMany(names.Count), Nouns(names));
        var fields = new List<InspectionField>
        {
            (RecordsMsg.ReadFromText, RecordsMsg.InodeReadFromText(PathValue.Local(device), raw.Group, ReportValues.Within(raw.InodeTable), raw.Index + 1, raw.InodesPerGroup, raw.Offset)),
            (RecordsMsg.InodeLayoutText, RecordsMsg.InodeLayoutValueText(raw.BlockSize, raw.InodeSize, raw.DescriptorSize)),
        };
        [return: Technical]
        string Hex(uint value) => raw.ChecksumHasHigh ? $"0x{value:X8}" : $"0x{value:X4}";
        if (raw.ComputedChecksum is { } computed)
            fields.Add((RecordsMsg.InodeChecksumText, raw.ChecksumMatches == true
                ? RecordsMsg.InodeChecksumMatchesText((raw.SeedInSuperblock, raw.ChecksumHasHigh) switch
                {
                    (true, true) => Ext4ChecksumBasis.SuperblockSeed,
                    (true, false) => Ext4ChecksumBasis.SuperblockSeedLowHalf,
                    (false, true) => Ext4ChecksumBasis.UuidSeed,
                    (false, false) => Ext4ChecksumBasis.UuidSeedLowHalf,
                }, Hex(raw.StoredChecksum), raw.InodeSize)
                : RecordsMsg.InodeChecksumDiffersText(Hex(raw.StoredChecksum), Hex(computed))));
        else fields.Add((RecordsMsg.InodeChecksumText, raw.NoChecksum ?? RecordsMsg.NoInodeChecksumText));
        if (raw is { SuperblockChecksumMatches: { } superblock, DescriptorChecksumMatches: { } descriptor })
            fields.Add((RecordsMsg.OtherChecksumsText, Fmt.Clauses(superblock ? RecordsMsg.SuperblockMatchesText : RecordsMsg.SuperblockDiffersText,
                descriptor ? RecordsMsg.DescriptorMatchesText(raw.Group) : RecordsMsg.DescriptorDiffersText(raw.Group))));
        if (raw.Version is { } version)
            fields.Add((ReportValues.Code("i_version"), raw.VersionHasHigh
                ? RecordsMsg.VersionValueText(ReportValues.Within(version), $"0x{version >> 32:X8}:{version & 0xFFFF_FFFF:X8}")
                : RecordsMsg.VersionLowHalfText(ReportValues.Within(version), $"0x{version:X8}")));
        if (raw.InodeSize > 128) fields.Add((RecordsMsg.ExtraFieldsText, RecordsMsg.ExtraFieldsValueText(raw.ExtraSize)));
        if (raw.DeletionTime != 0) fields.Add((ReportValues.Code("i_dtime"), RecordsMsg.OrphanListLinkText(raw.DeletionTime)));

        // Each field beside the kernel's: the size, blocks, and times can be behind it; the rest are copied at once.
        var rows = new List<LocalizedText[]>();
        List<Ext4Field> dataBehind = [], timesBehind = [], different = [];
        void Row(Ext4Field field, LocalizedText onDisk, LocalizedText? now, bool same, bool behind, List<Ext4Field> lagging)
        {
            rows.Add([RecordsMsg.InodeFieldLabelText(field), onDisk, now is null ? ReportValues.Code("—") : same ? RecordsMsg.SameInKernelText : now]);
            if (now is not null && !same) (behind ? lagging : different).Add(field);
        }
        bool regular = (raw.Mode & TypeMask) == 0x8000;
        static LocalizedText Octal(int mode) => ReportValues.Code(Convert.ToString(mode, 8).PadLeft(6, '0'));
        Row(Ext4Field.Mode, Octal(raw.Mode), live is null ? null : Octal(live.Mode), live?.Mode == raw.Mode, false, different);
        Row(Ext4Field.Links, N(raw.Links), live is null ? null : N(live.Links), live?.Links == raw.Links, false, different);
        Row(Ext4Field.Owner, N(raw.Uid), live is null ? null : N(live.Uid), live?.Uid == raw.Uid, false, different);
        Row(Ext4Field.Group, N(raw.Gid), live is null ? null : N(live.Gid), live?.Gid == raw.Gid, false, different);
        Row(Ext4Field.Size, N(raw.Size), live is null ? null : N(live.Size), live?.Size == raw.Size, regular && raw.Size < live?.Size, dataBehind);
        // The kernel adds the blocks it reserved for data not yet written (delayed allocation), and counts inline data.
        ulong inline = (raw.Flags & 0x1000_0000) != 0 && live is not null ? (live.Size + 511) / 512 : 0;
        Row(Ext4Field.Blocks, N(raw.Blocks), live is null ? null : N(live.Blocks), live?.Blocks == raw.Blocks + inline, regular && raw.Blocks + inline < live?.Blocks, dataBehind);
        // An inode without room for nanoseconds keeps whole seconds, while the kernel holds the nanoseconds in memory.
        void Time(Ext4Field field, Ext4Inode.Timestamp onDisk, Ext4Inode.Timestamp? now)
        {
            var kept = now is { } n && !raw.KeepsNanoseconds ? n with { Nanoseconds = 0 } : now;
            Row(field, T(onDisk), now is { } shown ? T(shown) : null, kept == onDisk, kept is { } later && onDisk.CompareTo(later) < 0, timesBehind);
        }
        Time(Ext4Field.Modified, raw.Modified, live?.Modified);
        Time(Ext4Field.Changed, raw.Changed, live?.Changed);
        Time(Ext4Field.Accessed, raw.Accessed, live?.Accessed);
        if (raw.Born is { } born) Row(Ext4Field.Born, T(born), live?.Born is { } b ? T(b) : null, live?.Born == born, false, different);
        Row(Ext4Field.Generation, N(raw.Generation), live?.Generation is { } g ? N(g) : null, live?.Generation == raw.Generation, false, different);
        uint shown = raw.Flags & Ext4VisibleFlags & (regular ? ~0x2000_0000u : ~0u); // project inherit is not shown for files
        Row(Ext4Field.Flags, ReportValues.Code($"0x{raw.Flags:X8}"), live?.Flags is { } f ? ReportValues.Code($"0x{f:X8}") : null, live?.Flags == shown, false, different);

        var lines = new List<LocalizedText>();
        void Say(LocalizedText text, bool strong = false) => lines.AddRange(RecordText.Wrap(text, 110, strong ? "⚠ " : "• "));
        if (raw.ChecksumMatches == false)
        {
            if (changedWhileRead) Say(RecordsMsg.InodeChangedWhileReadText);
            else
            {
                Say(RecordsMsg.InodeChecksumWrongText, strong: true);
                warnings.Add(RecordsMsg.InodeChecksumWarningText);
            }
        }
        if (raw.SuperblockChecksumMatches == false || raw.DescriptorChecksumMatches == false)
            Say(raw.DescriptorChecksumMatches != false ? RecordsMsg.SuperblockChecksumWrongText
                : raw.SuperblockChecksumMatches != false ? RecordsMsg.DescriptorChecksumWrongText(raw.Group)
                : RecordsMsg.BothChecksumsWrongText(raw.Group), strong: true);
        foreach (var note in raw.Notes) Say(note);
        if (dataBehind.Count > 0)
            Say(Fields(dataBehind, RecordsMsg.TableBehindKernelText));
        if (timesBehind.Count > 0)
            Say(Fields(timesBehind, RecordsMsg.TableOlderThanKernelText));
        if (different.Count > 0)
            Say(Fields(different, RecordsMsg.TableDiffersFromKernelText), strong: true);
        if (live is null) Say(RecordsMsg.KernelViewNotComparedText);
        else if (!regular && (raw.Mode & TypeMask) != 0x4000) Say(RecordsMsg.GenerationAndFlagsOfFilesOnlyText);
        if (!raw.KeepsNanoseconds) Say(RecordsMsg.NoRoomForNanosecondsText);
        uint hidden = raw.Flags & ~Ext4VisibleFlags;
        if (hidden != 0) Say(RecordsMsg.FlagsKeptByExt4Text($"0x{hidden:X8}", Words<Ext4HiddenFlag>(hidden, RecordsMsg.Ext4HiddenFlagNameText)));
        lines.AddRange(RecordText.Wrap(RecordsMsg.ReadThroughPageCacheText(PathValue.Local(device))));
        if (raw.Version is not null)
            lines.AddRange(RecordText.Wrap(RecordsMsg.VersionIsChangeCounterText("i_version")));
        lines.Add(RecordsMsg.InodeAsTableHoldsItText(raw.InodeSize));
        lines.AddRange(RecordText.HexLines(raw.Raw, 256));
        return new InspectionSection(title, fields) { Table = new InspectionTable([RecordsMsg.FieldText, RecordsMsg.InInodeTableText, RecordsMsg.WhatKernelShowsText], rows), Lines = lines };
    }
}
