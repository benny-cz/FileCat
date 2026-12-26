using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;

namespace FileCat.Core.HiddenData;

/// <summary>
/// What a stream or attribute says, decoded where its layout is known, documented or not (D-55): Mark-of-the-Web,
/// SmartScreen, WOF compression, Mac data on SMB shares, WSL's metadata, the kernel's caches, and catalog hints on
/// Windows; origins, SELinux labels, capabilities, and ACLs on Linux; quarantine, download origins and dates, Finder
/// information, file-system compression, provenance, and last use on macOS. Anything else is shown as its text or its
/// first bytes, never hidden. Every read is bounds-checked: the bytes come from the file, not from FileCat.
/// </summary>
public static class HiddenDataDecoder
{
    /// <summary>A one-line summary (for the list) and, where there is more, the lines behind it (for the viewer).</summary>
    public static (LocalizedText Summary, IReadOnlyList<LocalizedText> Details) Describe(HiddenItem item, ReadOnlySpan<byte> value)
    {
        try
        {
            return Decode(item, value) ?? Generic(item, value);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or FormatException or OverflowException)
        {
            return Generic(item, value);
        }
    }

    private static (LocalizedText, IReadOnlyList<LocalizedText>)? Decode(HiddenItem item, ReadOnlySpan<byte> v)
    {
        string name = item.Name;
        switch (item.Kind)
        {
            case HiddenKind.ResourceFork:
                return (HiddenDataMsg.ResourceForkSizeText(item.Size), []);
            case HiddenKind.Stream:
                return name.ToLowerInvariant() switch
                {
                    "zone.identifier" => MarkOfTheWeb(v),
                    "smartscreen" => (Text(v) is { Length: > 0 } by ? HiddenDataMsg.SmartScreenCheckedByText(by) : HiddenDataMsg.SmartScreenCheckedText, []),
                    "wofcompresseddata" => (HiddenDataMsg.WindowsOverlayDataText(item.Size), []),
                    "afp_afpinfo" => AfpInfo(v),
                    "afp_resource" => (HiddenDataMsg.MacForkOnShareText(item.Size), []),
                    "encryptable" => (HiddenDataMsg.MarkedForEncryptionText, []),
                    "com.dropbox.attrs" or "com.dropbox.attributes" => (HiddenDataMsg.DropboxAttributesText(item.Size), []),
                    "favicon" => (HiddenDataMsg.WebPageIconText(item.Size), []),
                    _ => null,
                };
            case HiddenKind.NtfsAttribute:
                return NtfsAttribute(name, v, item.Size);
            default:
                // By name, not by the system running: an attribute copied between Linux and a Mac still says what it says.
                return name.StartsWith("com.apple.", StringComparison.Ordinal) ? MacAttribute(name, v, item.Size) : LinuxAttribute(name, v);
        }
    }

    // ---- Windows ----------------------------------------------------------------------------------------------

    private static (LocalizedText, IReadOnlyList<LocalizedText>) MarkOfTheWeb(ReadOnlySpan<byte> v)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in Text(v).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (line.IndexOf('=') is > 0 and var eq) fields[line[..eq]] = line[(eq + 1)..];
        int? id = fields.TryGetValue("ZoneId", out var number) && int.TryParse(number, out int z) ? z : null;
        var zone = DownloadZones.Of(id);
        var details = fields.Select(f => f.Key switch
        {
            "ZoneId" => HiddenDataMsg.ZoneLineText(zone, f.Value),
            "HostUrl" => HiddenDataMsg.DownloadedFromLineText(f.Value),
            "ReferrerUrl" => HiddenDataMsg.LinkedFromLineText(f.Value),
            "LastWriterPackageFamilyName" => HiddenDataMsg.WrittenByAppLineText(f.Value),
            "AppZoneId" => HiddenDataMsg.AppZoneLineText(f.Value),
            _ => Fmt.LabelValue(LocalizedText.Foreign(f.Key), LocalizedText.Foreign(f.Value)),
        }).ToList();
        return (Fmt.Parts(HiddenDataMsg.MarkOfTheWebZoneText(zone, id ?? 0), fields.TryGetValue("HostUrl", out var host) ? LocalizedText.Foreign(host) : null), details);
    }

    /// <summary>AFP_AfpInfo (Samba and Windows keep a Mac's Finder information in it): 'AFP\0', version, …, FinderInfo at 16.</summary>
    private static (LocalizedText, IReadOnlyList<LocalizedText>)? AfpInfo(ReadOnlySpan<byte> v)
    {
        if (v.Length < 48 || !v[..4].SequenceEqual("AFP\0"u8)) return null;
        var (summary, details) = FinderInfo(v.Slice(16, 32));
        return (HiddenDataMsg.FinderInfoOnShareText(summary), details);
    }

    private static (LocalizedText, IReadOnlyList<LocalizedText>)? NtfsAttribute(string name, ReadOnlySpan<byte> v, long size)
    {
        string upper = name.ToUpperInvariant();
        switch (upper)
        {
            case "$LXUID" when v.Length >= 4:
                return (HiddenDataMsg.WslOwnerText(BinaryPrimitives.ReadUInt32LittleEndian(v)), []);
            case "$LXGID" when v.Length >= 4:
                return (HiddenDataMsg.WslGroupText(BinaryPrimitives.ReadUInt32LittleEndian(v)), []);
            case "$LXMOD" when v.Length >= 4:
                uint mode = BinaryPrimitives.ReadUInt32LittleEndian(v);
                return (HiddenDataMsg.WslModeText(Convert.ToString(mode, 8), UnixMode(mode)), []);
            case "$LXDEV" when v.Length >= 8:
                return (HiddenDataMsg.WslDeviceText(BinaryPrimitives.ReadUInt32LittleEndian(v), BinaryPrimitives.ReadUInt32LittleEndian(v[4..])), []);
            case "LXATTRB" when v.Length >= 56:
                // WSL 1's file attributes: flags, version, mode, uid, gid, rdev, then three nanosecond fields and three times.
                uint lxMode = BinaryPrimitives.ReadUInt32LittleEndian(v[4..]);
                uint uid = BinaryPrimitives.ReadUInt32LittleEndian(v[8..]), gid = BinaryPrimitives.ReadUInt32LittleEndian(v[12..]);
                return (HiddenDataMsg.Wsl1AttributesText(Convert.ToString(lxMode, 8), UnixMode(lxMode), uid, gid),
                [
                    HiddenDataMsg.AccessedLineText(UnixTime(BinaryPrimitives.ReadInt64LittleEndian(v[32..]), BinaryPrimitives.ReadUInt32LittleEndian(v[20..]))),
                    HiddenDataMsg.ModifiedLineText(UnixTime(BinaryPrimitives.ReadInt64LittleEndian(v[40..]), BinaryPrimitives.ReadUInt32LittleEndian(v[24..]))),
                    HiddenDataMsg.ChangedLineText(UnixTime(BinaryPrimitives.ReadInt64LittleEndian(v[48..]), BinaryPrimitives.ReadUInt32LittleEndian(v[28..]))),
                ]);
            case "$CI.CATALOGHINT":
                // Code Integrity's hint of the catalog that signs the file: a small header, then the catalog's name.
                string catalog = Printable(v.Length > 4 ? v[4..] : v).Trim();
                return (catalog.Length > 0 ? HiddenDataMsg.SignedByCatalogText(catalog) : HiddenDataMsg.CatalogHintText(size), []);
        }
        if (upper.StartsWith("$KERNEL.PURGE.", StringComparison.Ordinal) || upper.StartsWith("$KERNEL.SMARTLOCKER.", StringComparison.Ordinal))
            return (HiddenDataMsg.KeptByWindowsKernelText(name[8..], size), [HexLine(v)]);
        return null;
    }

    // ---- Linux ------------------------------------------------------------------------------------------------

    private static (LocalizedText, IReadOnlyList<LocalizedText>)? LinuxAttribute(string name, ReadOnlySpan<byte> v) => name switch
    {
        "user.xdg.origin.url" => (HiddenDataMsg.DownloadedFromText(Text(v)), []),
        "user.xdg.referrer.url" => (HiddenDataMsg.LinkedFromText(Text(v)), []),
        "user.xdg.comment" => (HiddenDataMsg.CommentValueText(Text(v)), []),
        "user.xdg.publisher" => (HiddenDataMsg.PublishedByText(Text(v)), []),
        "security.selinux" => (HiddenDataMsg.SelinuxLabelText(Text(v)), []),
        "security.apparmor" => (HiddenDataMsg.AppArmorProfileText(Text(v)), []),
        "security.SMACK64" => (HiddenDataMsg.SmackLabelText(Text(v)), []),
        "security.capability" => Capabilities(v) is { } capabilities ? (Fmt.LabelValue(HiddenDataMsg.CapabilitiesText, capabilities), []) : null,
        "system.posix_acl_access" => PosixAcl(v, HiddenDataMsg.AccessListText),
        "system.posix_acl_default" => PosixAcl(v, HiddenDataMsg.DefaultAccessListText),
        "security.ima" => (HiddenDataMsg.ImaMeasurementText(v.Length), [HexLine(v)]),
        "security.evm" => (HiddenDataMsg.EvmSignatureText(v.Length), [HexLine(v)]),
        "system.data" => (HiddenDataMsg.InlineDataText(v.Length), []),
        _ => null,
    };

    [FormatIdentifiers]
    private static readonly string[] CapabilityNames =
    [
        "cap_chown", "cap_dac_override", "cap_dac_read_search", "cap_fowner", "cap_fsetid", "cap_kill", "cap_setgid", "cap_setuid",
        "cap_setpcap", "cap_linux_immutable", "cap_net_bind_service", "cap_net_broadcast", "cap_net_admin", "cap_net_raw", "cap_ipc_lock",
        "cap_ipc_owner", "cap_sys_module", "cap_sys_rawio", "cap_sys_chroot", "cap_sys_ptrace", "cap_sys_pacct", "cap_sys_admin",
        "cap_sys_boot", "cap_sys_nice", "cap_sys_resource", "cap_sys_time", "cap_sys_tty_config", "cap_mknod", "cap_lease",
        "cap_audit_write", "cap_audit_control", "cap_setfcap", "cap_mac_override", "cap_mac_admin", "cap_syslog", "cap_wake_alarm",
        "cap_block_suspend", "cap_audit_read", "cap_perfmon", "cap_bpf", "cap_checkpoint_restore",
    ];

    /// <summary>A capability by its number; a kernel newer than this table may define more.</summary>
    [FormatIdentifiers]
    private static string CapabilityName(int capability) => capability < CapabilityNames.Length ? CapabilityNames[capability] : $"cap_{capability}";

    /// <summary>vfs_cap_data (revision 2 or 3): the file's capabilities, written as getcap writes them.</summary>
    internal static LocalizedText? Capabilities(ReadOnlySpan<byte> v)
    {
        if (v.Length < 20) return null;
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(v);
        uint revision = magic & 0xFF000000;
        if (revision is not (0x02000000 or 0x03000000)) return null;
        bool effective = (magic & 1) != 0;
        ulong permitted = BinaryPrimitives.ReadUInt32LittleEndian(v[4..]) | (ulong)BinaryPrimitives.ReadUInt32LittleEndian(v[12..]) << 32;
        ulong inheritable = BinaryPrimitives.ReadUInt32LittleEndian(v[8..]) | (ulong)BinaryPrimitives.ReadUInt32LittleEndian(v[16..]) << 32;
        uint? root = revision == 0x03000000 && v.Length >= 24 ? BinaryPrimitives.ReadUInt32LittleEndian(v[20..]) : null;
        ulong both = permitted & inheritable;
        string? user = root is { } id ? RootId(id) : null;
        if ((permitted | inheritable) == 0) return user is null ? HiddenDataMsg.NoCapabilitiesText : HiddenDataMsg.NoCapabilitiesForUserText(user);
        string?[] sets = [Set(both, effective ? "=eip" : "=ip"), Set(permitted & ~both, effective ? "=ep" : "=p"), Set(inheritable & ~both, "=i"), user];
        return Identifier(string.Join(" ", sets.OfType<string>()));

        static string? Set(ulong bits, [Technical] string flags) =>
            bits == 0 ? null : string.Join(",", Enumerable.Range(0, 64).Where(i => (bits >> i & 1) != 0).Select(CapabilityName)) + flags;
    }

    /// <summary>The user of a namespace whose root the capabilities hold for, as getcap writes it.</summary>
    [return: Technical]
    private static string RootId(uint id) => $"[rootid={id}]";

    /// <summary>A POSIX ACL as the kernel stores it: version 2, then tag, permissions, and id per entry.</summary>
    internal static (LocalizedText, IReadOnlyList<LocalizedText>)? PosixAcl(ReadOnlySpan<byte> v, Func<string, LocalizedText> list)
    {
        if (v.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(v) != 2) return null;
        var entries = new List<string>();
        for (int at = 4; at + 8 <= v.Length; at += 8)
        {
            ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(v[at..]);
            ushort perm = BinaryPrimitives.ReadUInt16LittleEndian(v[(at + 2)..]);
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(v[(at + 4)..]);
            entries.Add(AclEntry(tag, perm, id));
        }
        return (list(string.Join(",", entries)), entries.ConvertAll(Identifier));
    }

    /// <summary>An entry of a POSIX ACL as Linux writes it: "user:1000:rw-".</summary>
    [return: Technical]
    private static string AclEntry(ushort tag, ushort perm, uint id)
    {
        string rwx = $"{((perm & 4) != 0 ? 'r' : '-')}{((perm & 2) != 0 ? 'w' : '-')}{((perm & 1) != 0 ? 'x' : '-')}";
        return tag switch
        {
            0x01 => $"user::{rwx}",
            0x02 => $"user:{id}:{rwx}",
            0x04 => $"group::{rwx}",
            0x08 => $"group:{id}:{rwx}",
            0x10 => $"mask::{rwx}",
            0x20 => $"other::{rwx}",
            _ => $"tag {tag}:{id}:{rwx}",
        };
    }

    private static LocalizedText Identifier(string text) => LocalizedText.Of(MessageArg.Code(text));

    /// <summary>A line of the value itself, whole: the viewer shows it.</summary>
    private static LocalizedText Line(string text) => LocalizedText.Of(MessageArg.Text(text, LongestLine));

    private const int LongestLine = 65_535;

    // ---- macOS ------------------------------------------------------------------------------------------------

    private static (LocalizedText, IReadOnlyList<LocalizedText>)? MacAttribute(string name, ReadOnlySpan<byte> v, long size)
    {
        switch (name)
        {
            case "com.apple.quarantine":
                return Quarantine(Text(v));
            case "com.apple.metadata:kMDItemWhereFroms":
                var froms = BinaryPlist.Strings(v);
                return froms.Count > 0 ? (HiddenDataMsg.DownloadedFromText(froms[0]), froms.Select((f, i) => i == 0 ? HiddenDataMsg.FromLineText(f) : HiddenDataMsg.ViaLineText(f)).ToList()) : null;
            case "com.apple.metadata:kMDItemDownloadedDate":
                var dates = BinaryPlist.Dates(v);
                return dates.Count > 0 ? (HiddenDataMsg.DownloadedAtText(dates[0].ToLocalTime()), []) : null;
            case "com.apple.metadata:_kMDItemUserTags":
                return FinderTags(v);
            case "com.apple.FinderInfo" when v.Length >= 32:
                return FinderInfo(v[..32]);
            case "com.apple.ResourceFork":
                return (HiddenDataMsg.ResourceForkSizeText(size), []);
            case "com.apple.decmpfs":
                return Decmpfs(v);
            case "com.apple.lastuseddate#PS" when v.Length >= 16:
                return (HiddenDataMsg.LastOpenedText(UnixTime(BinaryPrimitives.ReadInt64LittleEndian(v), (uint)BinaryPrimitives.ReadUInt64LittleEndian(v[8..]))), []);
            case "com.apple.provenance":
                // Undocumented (macOS 13 and later): a version header, then an 8-byte provenance identifier.
                return v.Length >= 11
                    ? (HiddenDataMsg.ProvenanceIdText(BinaryPrimitives.ReadUInt64LittleEndian(v[3..]).ToString("X16", CultureInfo.InvariantCulture)), [HexLine(v)])
                    : (HiddenDataMsg.ProvenanceText(size), [HexLine(v)]);
            case "com.apple.macl":
                // Undocumented: the apps macOS let open this file through a user's choice, as UUIDs after a 2-byte header each.
                var apps = new List<string>();
                for (int at = 0; at + 18 <= v.Length; at += 18)
                    if (v.Slice(at + 2, 16).IndexOfAnyExcept((byte)0) >= 0) apps.Add(new Guid(v.Slice(at + 2, 16), bigEndian: true).ToString().ToUpperInvariant());
                return (apps.Count == 0 ? HiddenDataMsg.NoAppsGrantedAccessText : HiddenDataMsg.AppsGrantedAccessText(apps.Count), apps.ConvertAll(Identifier));
            case "com.apple.rootless":
                return (Text(v) is { Length: > 0 } label ? HiddenDataMsg.SystemIntegrityProtectionLabelText(label) : HiddenDataMsg.SystemIntegrityProtectionText, []);
            case "com.apple.TextEncoding":
                return (HiddenDataMsg.TextEncodingNameText(Text(v).Split(';')[0]), []);
            case "com.apple.lastuseddate":
                return (HiddenDataMsg.LastOpenedOldFormText(size), []);
        }
        return name.StartsWith("com.apple.metadata:", StringComparison.Ordinal) && BinaryPlist.Strings(v) is { Count: > 0 } strings
            ? (Fmt.LabelValue(LocalizedText.Foreign(name["com.apple.metadata:".Length..]), LocalizedText.Foreign(string.Join(", ", strings))), strings.ConvertAll(Line))
            : null;
    }

    private static (LocalizedText, IReadOnlyList<LocalizedText>)? FinderTags(ReadOnlySpan<byte> value)
    {
        var names = BinaryPlist.Strings(value).Select(raw =>
        {
            // Finder keeps a one-digit color index after the tag's name. It is not part of that name.
            if (raw.Length >= 2 && raw[^2] == '\n' && raw[^1] is >= '0' and <= '7') raw = raw[..^2];
            string clean = new(raw.Select(c => char.IsControl(c) ? ' ' : c).ToArray());
            clean = clean.Trim();
            return clean.Length > 120 ? clean[..120] + "…" : clean;
        }).Where(name => name.Length > 0).ToList();
        if (names.Count == 0) return null;
        var tags = names.ConvertAll(LocalizedText.Foreign);
        IReadOnlyList<LocalizedText> details = tags.Count <= 32 ? tags : [.. tags.Take(32), HiddenDataMsg.MoreTagsNotShownText(tags.Count - 32)];
        return (HiddenDataMsg.FinderTagsText(Count.OneOrMany(tags.Count), Fmt.List(tags, ListKind.Plain, 3, tags.Count - 3)), details);
    }

    /// <summary>"flags;hex seconds;agent;event UUID".</summary>
    internal static (LocalizedText, IReadOnlyList<LocalizedText>) Quarantine(string text)
    {
        var parts = text.Split(';');
        var details = new List<LocalizedText>();
        string? app = parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null;
        DateTime? when = parts.Length > 1 && long.TryParse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime : null;
        var summary = (app, when) switch
        {
            ({ } by, { } at) => HiddenDataMsg.QuarantinedByAtText(by, at),
            ({ } by, null) => HiddenDataMsg.QuarantinedByText(by),
            (null, { } at) => HiddenDataMsg.QuarantinedAtText(at),
            _ => HiddenDataMsg.QuarantinedText,
        };
        if (when is { } time) details.Add(HiddenDataMsg.WhenLineText(time));
        if (uint.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint flags))
            details.Add((flags & 0x40) != 0 ? HiddenDataMsg.FlagsApprovedLineText(FlagsText(flags)) : HiddenDataMsg.FlagsLineText(FlagsText(flags)));
        if (parts.Length > 3 && parts[3].Length > 0) details.Add(HiddenDataMsg.EventLineText(parts[3]));
        return (summary, details);
    }

    [return: Technical]
    private static string FlagsText(uint flags) => $"0x{flags:X4}";

    /// <summary>The classic Finder information: type and creator codes, and flags.</summary>
    private static (LocalizedText, IReadOnlyList<LocalizedText>) FinderInfo(ReadOnlySpan<byte> v)
    {
        if (v.IndexOfAnyExcept((byte)0) < 0) return (HiddenDataMsg.FinderInfoEmptyText, []);
        string Code(ReadOnlySpan<byte> c) => c.IndexOfAnyExcept((byte)0) < 0 ? "" : Encoding.Latin1.GetString(c);
        string type = Code(v[..4]), creator = Code(v[4..8]);
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(v[8..]);
        var parts = new List<LocalizedText>();
        if (type.Length > 0) parts.Add(HiddenDataMsg.FinderTypeText(type));
        if (creator.Length > 0) parts.Add(HiddenDataMsg.FinderCreatorText(creator));
        if ((flags & 0x8000) != 0) parts.Add(HiddenDataMsg.FinderAliasText);
        if ((flags & 0x4000) != 0) parts.Add(HiddenDataMsg.FinderInvisibleText);
        if ((flags & 0x2000) != 0) parts.Add(HiddenDataMsg.FinderHasBundleText);
        if ((flags & 0x1000) != 0) parts.Add(HiddenDataMsg.FinderNameLockedText);
        if ((flags & 0x0800) != 0) parts.Add(HiddenDataMsg.FinderStationeryText);
        if ((flags & 0x0400) != 0) parts.Add(HiddenDataMsg.FinderCustomIconText);
        if ((flags & 0x000E) != 0) parts.Add(HiddenDataMsg.FinderColorLabelText((flags & 0x000E) >> 1));
        return (HiddenDataMsg.FinderInfoText(parts.Count > 0 ? Fmt.List(parts, ListKind.Plain) : HiddenDataMsg.FinderFlagsText(FlagsText(flags))), []);
    }

    /// <summary>A bounded decmpfs header claim, independent of the object's current compression flag/representation.</summary>
    private static (LocalizedText, IReadOnlyList<LocalizedText>)? Decmpfs(ReadOnlySpan<byte> v)
    {
        if (v.Length < 4 || !v[..4].SequenceEqual("fpmc"u8)) return null;
        if (v.Length < 16) return (HiddenDataMsg.CompressionHeaderTruncatedText, [HexLine(v)]);
        uint type = BinaryPrimitives.ReadUInt32LittleEndian(v[4..]);
        ulong size = BinaryPrimitives.ReadUInt64LittleEndian(v[8..]);
        if (CompressionMethod(type) is not { } method)
            return (HiddenDataMsg.CompressionHeaderUnknownText(type), [HiddenDataMsg.CompressionRawBytesText(Convert.ToHexString(v.Slice(8, 8)).ToLowerInvariant())]);
        if (size > long.MaxValue)
            // l10n: technical (the digits of a value beyond the range of sizes)
            return (HiddenDataMsg.CompressionHeaderTooLargeText(method.Place, method.Format),
                [HiddenDataMsg.CompressionUnsignedSizeText(size.ToString(CultureInfo.InvariantCulture))]);
        return (HiddenDataMsg.CompressionHeaderText(method.Place, method.Format, (long)size), [HiddenDataMsg.CompressionNotActiveText]);
    }

    /// <summary>What a type number of the header stands for; null: a type that FileCat does not know.</summary>
    private static (MacCompression Place, string Format)? CompressionMethod(uint type)
    {
        bool isInFork = type % 2 == 0;
        if (type is 9 or 10) return (isInFork ? MacCompression.StoredInResourceFork : MacCompression.StoredInAttribute, "");
        return CompressionName(type) is { } name ? (isInFork ? MacCompression.InResourceFork : MacCompression.InAttribute, name) : null;
    }

    [FormatIdentifiers]
    private static string? CompressionName(uint type) => type switch
    {
        3 or 4 => "zlib",
        7 or 8 => "LZVN",
        11 or 12 => "LZFSE",
        13 or 14 => "LZBITMAP",
        _ => null,
    };

    // ---- Anything else ----------------------------------------------------------------------------------------

    private static (LocalizedText, IReadOnlyList<LocalizedText>) Generic(HiddenItem item, ReadOnlySpan<byte> v)
    {
        if (item.Size == 0 || v.Length == 0) return (HiddenDataMsg.EmptyValueText, []);
        string? text = LooksLikeText(v) ? Text(v) : null;
        if (text is { Length: > 0 })
        {
            string first = text.Split('\n')[0].Trim();
            return (LocalizedText.Foreign(first.Length > 160 ? first[..160] + "…" : first), text.Split('\n').Take(50).Select(l => Line(l.TrimEnd('\r'))).ToList());
        }
        return (HiddenDataMsg.BinaryDataSizeText(item.Size), [HexLine(v)]);
    }

    private static bool LooksLikeText(ReadOnlySpan<byte> v)
    {
        var sample = v[..Math.Min(v.Length, 4096)];
        if (sample.TrimEnd((byte)0).IndexOf((byte)0) >= 0) return false;
        try
        {
            string s = new UTF8Encoding(false, true).GetString(sample.TrimEnd((byte)0));
            return s.All(c => !char.IsControl(c) || c is '\n' or '\r' or '\t');
        }
        catch (DecoderFallbackException) { return false; }
    }

    private static string Text(ReadOnlySpan<byte> v)
    {
        var bytes = v[..Math.Min(v.Length, 64 * 1024)].TrimEnd((byte)0);
        if (bytes.StartsWith("﻿"u8)) bytes = bytes[3..];
        return Encoding.UTF8.GetString(bytes).Trim();
    }

    private static string Printable(ReadOnlySpan<byte> v)
    {
        var text = new StringBuilder();
        foreach (byte b in v[..Math.Min(v.Length, 1024)])
            if (b is >= 0x20 and < 0x7F) text.Append((char)b);
        return text.ToString();
    }

    private static LocalizedText HexLine(ReadOnlySpan<byte> v)
    {
        string hex = Convert.ToHexString(v[..Math.Min(v.Length, 64)]).ToLowerInvariant();
        return Identifier(v.Length > 64 ? hex + "…" : hex);
    }

    private static string UnixMode(uint mode)
    {
        char Kind() => (mode & 0xF000) switch { 0x4000 => 'd', 0xA000 => 'l', 0x2000 => 'c', 0x6000 => 'b', 0x1000 => 'p', 0xC000 => 's', _ => '-' };
        var s = new StringBuilder().Append(Kind());
        for (int shift = 6; shift >= 0; shift -= 3)
        {
            uint bits = mode >> shift & 7;
            s.Append((bits & 4) != 0 ? 'r' : '-').Append((bits & 2) != 0 ? 'w' : '-').Append((bits & 1) != 0 ? 'x' : '-');
        }
        return s.ToString();
    }

    private static DateTime UnixTime(long seconds, uint nanoseconds) =>
        DateTime.UnixEpoch.AddSeconds(Math.Clamp(seconds, -62135596800L, 253402300799L - 1)).AddTicks(Math.Min(nanoseconds, 999_999_999u) / 100).ToLocalTime();
}

/// <summary>Just enough of Apple's binary property lists to read strings and dates (bounded, no recursion limit abuse).</summary>
internal static class BinaryPlist
{
    public static List<string> Strings(ReadOnlySpan<byte> v)
    {
        var result = new List<string>();
        Walk(v, (kind, value) => { if (kind == 's') result.Add((string)value); });
        return result;
    }

    public static List<DateTime> Dates(ReadOnlySpan<byte> v)
    {
        var result = new List<DateTime>();
        Walk(v, (kind, value) => { if (kind == 'd') result.Add((DateTime)value); });
        return result;
    }

    private static void Walk(ReadOnlySpan<byte> v, Action<char, object> found)
    {
        if (v.Length < 40 || !v[..8].SequenceEqual("bplist00"u8)) return;
        var trailer = v[^32..];
        int offsetSize = trailer[6], refSize = trailer[7];
        long count = BinaryPrimitives.ReadInt64BigEndian(trailer[8..]), top = BinaryPrimitives.ReadInt64BigEndian(trailer[16..]);
        long table = BinaryPrimitives.ReadInt64BigEndian(trailer[24..]);
        if (offsetSize is < 1 or > 8 || refSize is < 1 or > 8 || count is < 1 or > 4096 || top >= count || table < 8 || table + count * offsetSize > v.Length - 32) return;
        var bytes = v.ToArray();
        long Read(int at, int size)
        {
            long n = 0;
            for (int i = 0; i < size; i++) n = n << 8 | bytes[at + i];
            return n;
        }
        long OffsetOf(long obj) => Read((int)(table + obj * offsetSize), offsetSize);
        var visiting = new HashSet<long>();
        void Visit(long obj, int depth)
        {
            if (depth > 8 || obj < 0 || obj >= count || !visiting.Add(obj)) return;
            int at = (int)OffsetOf(obj);
            if (at < 8 || at >= table) return;
            int marker = bytes[at], high = marker >> 4, low = marker & 0xF;
            int length = low, start = at + 1;
            if (high is 0x5 or 0x6 or 0xA && low == 0xF)
            {
                int intSize = 1 << (bytes[at + 1] & 0xF);
                length = (int)Read(at + 2, intSize);
                start = at + 2 + intSize;
            }
            switch (high)
            {
                case 0x5 when start + length <= table:
                    found('s', Encoding.ASCII.GetString(bytes, start, length));
                    break;
                case 0x6 when start + 2 * length <= table:
                    found('s', Encoding.BigEndianUnicode.GetString(bytes, start, 2 * length));
                    break;
                case 0x3 when marker == 0x33 && at + 9 <= table:
                    double seconds = BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(at + 1)));
                    if (double.IsFinite(seconds) && Math.Abs(seconds) < 1e11) found('d', new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(seconds));
                    break;
                case 0xA when start + length * refSize <= table:
                    for (int i = 0; i < length && i < 256; i++) Visit(Read(start + i * refSize, refSize), depth + 1);
                    break;
            }
        }
        Visit(top, 0);
    }
}
