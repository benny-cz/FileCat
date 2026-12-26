using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using static FileCat.Core.Inspect.ReportValues;

namespace FileCat.Core.Inspect;

/// <summary>
/// Android packages: APK (binary XML manifest) and AAB (protocol-buffer manifest). Package name, versions, SDK levels,
/// permissions, components, debuggable, ABIs, and whether a signature is present (never verified). The ZIP is read under
/// the same entry and size limits as elsewhere; nothing is executed or decompiled.
/// </summary>
public static class ApkInspector
{
    private const int MaxEntries = 200_000;
    private const int MaxManifest = 4 * 1024 * 1024;
    private const int MaxPermissions = 200;
    [Technical]
    private const string ManifestEntry = "AndroidManifest.xml", BundleManifestEntry = "base/manifest/AndroidManifest.xml";

    public static InspectionReport? Inspect(IContentSource source, CancellationToken ct)
    {
        var r = new ContentReader(source);
        var head = r.Read(0, 4);
        if (head.Length < 4 || head[0] != 'P' || head[1] != 'K' || head[2] != 3 || head[3] != 4) return null;
        long cdOffset = CentralDirectory(r, out int declaredEntries);
        if (declaredEntries > MaxEntries) return null;
        ZipArchive zip;
        try { zip = Archives.ArchiveLegacyNames.OpenZip(new ContentStream(source), leaveOpen: true); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException) { return null; }
        using (zip)
        {
            // The entry list is read on first use; a damaged one means this is no package FileCat can describe.
            ZipArchiveEntry? apkManifest, aabManifest;
            List<string> entries;
            try
            {
                apkManifest = zip.GetEntry(ManifestEntry);
                aabManifest = apkManifest is null ? zip.GetEntry(BundleManifestEntry) : null;
                if (apkManifest is null && aabManifest is null) return null;
                entries = zip.Entries.Take(MaxEntries).Select(e => e.FullName).ToList();
            }
            catch (InvalidDataException) { return null; }
            var warnings = new List<LocalizedText>();
            var manifest = new Manifest();
            byte[]? data;
            try { data = ReadEntry(apkManifest ?? aabManifest!, warnings); }
            catch (InvalidDataException ex)
            {
                warnings.Add(InspectMsg.ManifestCannotBeReadText(ErrorText.ForPeople(ex)));
                data = null;
            }
            if (data is not null)
            {
                try
                {
                    if (apkManifest is not null) BinaryXml.Parse(data, manifest, ct);
                    else ProtoXml.Parse(data, manifest, ct);
                }
                catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException or InvalidDataException or OverflowException)
                {
                    warnings.Add(InspectMsg.ManifestDamagedText(ErrorText.ForPeople(ex)));
                }
            }
            var package = new List<InspectionField>();
            void Add(LocalizedText name, LocalizedText value, string? key = null)
            {
                if (!value.IsEmpty) package.Add(new(name, value) { Key = key });
            }
            Add(InspectMsg.PackageText, Outside(manifest.Package));
            Add(InspectMsg.VersionText, manifest.VersionName is null ? Outside(manifest.VersionCode) : InspectMsg.VersionWithCodeText(manifest.VersionName, manifest.VersionCode ?? "?"));
            Add(InspectMsg.MinimumSdkText, Sdk(manifest.MinSdk), InspectionSection.Keys.MinimumSdk);
            Add(InspectMsg.TargetSdkText, Sdk(manifest.TargetSdk), InspectionSection.Keys.TargetSdk);
            Add(InspectMsg.ApplicationLabelText, Outside(manifest.Label));
            if (manifest.Debuggable) package.Add((InspectMsg.DebuggableText, InspectMsg.YesDebugBuildText));
            if (manifest.AllowBackup is { } backup) package.Add((InspectMsg.AllowsBackupText, backup ? InspectMsg.YesText : InspectMsg.NoText));
            var sections = new List<InspectionSection> { new(InspectMsg.PackageText, package) };
            if (manifest.Components.Count > 0)
                sections.Add(new InspectionSection(InspectMsg.AppComponentsText, manifest.Components.Select(kv => new InspectionField(Code(kv.Key),
                    kv.Value.Exported > 0 ? InspectMsg.ValueWithMeaningText(Count(kv.Value.Count), InspectMsg.ExportedComponentsText(kv.Value.Exported)) : Count(kv.Value.Count))).ToList()));
            if (manifest.Permissions.Count > 0)
                sections.Add(new InspectionSection(InspectMsg.PermissionsText(manifest.Permissions.Count), manifest.Permissions.Select(p => new InspectionField(Outside(p), LocalizedText.Empty)).ToList()));

            // Contents: dex files, native code, modules.
            var contents = new List<InspectionField>();
            int dex = entries.Count(n => n.EndsWith(".dex", StringComparison.OrdinalIgnoreCase));
            if (dex > 0) contents.Add((InspectMsg.DexFilesText, Count(dex)));
            string[] abis = [.. entries.Select(n => n.Split('/')).Where(p => p.Length >= 3 && p[^3] == "lib").Select(p => p[^2]).Distinct().Order()];
            if (abis.Length > 0) contents.Add((InspectMsg.NativeCodeText, Names(abis)));
            if (aabManifest is not null)
            {
                string[] modules = [.. entries.Where(n => n.EndsWith("/manifest/AndroidManifest.xml", StringComparison.Ordinal)).Select(n => n.Split('/')[0]).Order()];
                contents.Add((InspectMsg.ModulesText, Names(modules)));
            }
            contents.Add((InspectMsg.EntriesText, Count(entries.Count)));
            sections.Add(new InspectionSection(InspectMsg.ContentsText, contents));

            // Signatures: JAR signing (v1) files, and the APK Signing Block (v2+) just before the central directory.
            bool v1 = entries.Any(n => n.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase) &&
                                       (n.EndsWith(".RSA", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".DSA", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".EC", StringComparison.OrdinalIgnoreCase)));
            bool block = cdOffset >= 16 && r.Read(cdOffset - 16, 16) is { Length: 16 } magic && magic.AsSpan().SequenceEqual("APK Sig Block 42"u8);
            var schemes = new List<LocalizedText>();
            if (v1) schemes.Add(Code("JAR (v1)"));
            if (block) schemes.Add(InspectMsg.ApkSigningBlockText);
            sections.Add(new InspectionSection(InspectMsg.SignatureText, [
                (InspectMsg.StatusText, v1 || block ? InspectMsg.SignaturePresentNotVerifiedText : InspectMsg.NoSignatureText),
                (InspectMsg.SchemesText, schemes.Count > 0 ? Fmt.List(schemes, ListKind.Plain) : InspectMsg.NoneText),
            ]));
            return new InspectionReport(apkManifest is not null ? InspectMsg.AndroidPackageReportText : InspectMsg.AndroidAppBundleReportText, sections, warnings);
        }
    }

    private static LocalizedText Sdk(string? level) => !int.TryParse(level, out int n) ? Outside(level)
        : InspectMsg.ValueWithMeaningText(Plain(n), AndroidVersion(n) is { } version ? Code(version) : InspectMsg.Android16OrLaterText);

    /// <summary>The Android with an API level; null for the newest one and those after it.</summary>
    [FormatIdentifiers]
    private static string? AndroidVersion(int api) => api switch
    {
        >= 36 => null,
        35 => "Android 15",
        34 => "Android 14",
        33 => "Android 13",
        32 or 31 => "Android 12",
        30 => "Android 11",
        29 => "Android 10",
        28 => "Android 9",
        27 or 26 => "Android 8",
        25 or 24 => "Android 7",
        23 => "Android 6",
        22 or 21 => "Android 5",
        >= 14 => "Android 4",
        _ => "Android 1–3",
    };

    private static byte[]? ReadEntry(ZipArchiveEntry entry, List<LocalizedText> warnings)
    {
        if (entry.Length > MaxManifest)
        {
            warnings.Add(InspectMsg.ManifestTooLargeToReadText);
            return null;
        }
        using var s = entry.Open();
        var buffer = new byte[(int)Math.Max(0, entry.Length)];
        int total = 0, n;
        while (total < buffer.Length && (n = s.Read(buffer, total, buffer.Length - total)) > 0) total += n;
        return buffer[..total];
    }

    /// <summary>The central directory's offset and entry count from the end-of-central-directory record, or -1.</summary>
    private static long CentralDirectory(ContentReader r, out int entries)
    {
        entries = 0;
        long length = r.Length;
        if (length < 22) return -1;
        int window = (int)Math.Min(length, 66 * 1024);
        var tail = r.Read(length - window, window);
        for (int i = tail.Length - 22; i >= 0; i--)
        {
            if (tail[i] != 'P' || tail[i + 1] != 'K' || tail[i + 2] != 5 || tail[i + 3] != 6) continue;
            entries = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 10));
            return BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i + 16));
        }
        return -1;
    }

    internal sealed class Manifest
    {
        public string? Package, VersionCode, VersionName, MinSdk, TargetSdk, Label;
        public bool Debuggable;
        public bool? AllowBackup;
        public List<string> Permissions { get; } = [];
        public SortedDictionary<string, (int Count, int Exported)> Components { get; } = new(StringComparer.Ordinal);

        /// <summary>One element with its attributes (by name, falling back to known resource IDs).</summary>
        public void Element(string name, IReadOnlyList<(string Name, string? Value)> attributes)
        {
            string? A(string key) => attributes.FirstOrDefault(a => a.Name == key).Value;
            switch (name)
            {
                case "manifest":
                    Package ??= A("package");
                    VersionCode ??= A("versionCode");
                    VersionName ??= A("versionName");
                    break;
                case "uses-sdk":
                    MinSdk ??= A("minSdkVersion");
                    TargetSdk ??= A("targetSdkVersion");
                    break;
                case "uses-permission" or "uses-permission-sdk-23" when A("name") is { } permission && Permissions.Count < MaxPermissions:
                    Permissions.Add(permission);
                    break;
                case "application":
                    Label ??= A("label");
                    Debuggable |= A("debuggable") is "true";
                    if (A("allowBackup") is { } backup) AllowBackup = backup == "true";
                    break;
                case "activity" or "activity-alias" or "service" or "receiver" or "provider":
                    var (count, exported) = Components.GetValueOrDefault(name);
                    Components[name] = (count + 1, exported + (A("exported") is "true" ? 1 : 0));
                    break;
            }
        }
    }

    /// <summary>Android's binary XML (AXML) as found in APKs.</summary>
    internal static class BinaryXml
    {
        /// <summary>The name of an attribute that the manifest gives only by its number, or null for one that is not read here.</summary>
        [FormatIdentifiers]
        private static string? KnownName(uint id) => id switch
        {
            0x0101021B => "versionCode",
            0x0101021C => "versionName",
            0x0101020C => "minSdkVersion",
            0x01010270 => "targetSdkVersion",
            0x01010003 => "name",
            0x0101000F => "debuggable",
            0x01010001 => "label",
            0x01010280 => "allowBackup",
            0x01010010 => "exported",
            _ => null,
        };

        public static void Parse(byte[] data, Manifest manifest, CancellationToken ct)
        {
            if (data.Length < 8 || BinaryPrimitives.ReadUInt16LittleEndian(data) != 0x0003) throw Fault.New<InvalidDataException>(InspectMsg.NotBinaryXmlText);
            string[] strings = [];
            uint[] resourceIds = [];
            int pos = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2));
            int chunks = 0;
            while (pos + 8 <= data.Length && chunks++ < 100_000)
            {
                ct.ThrowIfCancellationRequested();
                ushort type = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos));
                ushort headerSize = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 2));
                int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4));
                if (size < 8 || pos + size > data.Length) break;
                var chunk = data.AsSpan(pos, size);
                switch (type)
                {
                    case 0x0001: strings = StringPool(chunk, ct); break;
                    case 0x0180:
                        resourceIds = new uint[(size - headerSize) / 4];
                        for (int i = 0; i < resourceIds.Length; i++) resourceIds[i] = BinaryPrimitives.ReadUInt32LittleEndian(chunk[(headerSize + i * 4)..]);
                        break;
                    case 0x0102 when size >= 36:
                        string Str(uint index) => index < strings.Length ? strings[index] : string.Empty;
                        var name = Str(BinaryPrimitives.ReadUInt32LittleEndian(chunk[20..]));
                        int attrStart = BinaryPrimitives.ReadUInt16LittleEndian(chunk[24..]);
                        int attrSize = BinaryPrimitives.ReadUInt16LittleEndian(chunk[26..]);
                        int attrCount = BinaryPrimitives.ReadUInt16LittleEndian(chunk[28..]);
                        var attributes = new List<(string, string?)>();
                        for (int i = 0; i < attrCount && attrSize >= 20; i++)
                        {
                            int a = 16 + attrStart + i * attrSize;
                            if (a + 20 > size) break;
                            uint nameIndex = BinaryPrimitives.ReadUInt32LittleEndian(chunk[(a + 4)..]);
                            uint raw = BinaryPrimitives.ReadUInt32LittleEndian(chunk[(a + 8)..]);
                            byte dataType = chunk[a + 15];
                            uint value = BinaryPrimitives.ReadUInt32LittleEndian(chunk[(a + 16)..]);
                            string attrName = Str(nameIndex);
                            if (attrName.Length == 0 && nameIndex < resourceIds.Length && KnownName(resourceIds[nameIndex]) is { } known) attrName = known;
                            string? text = dataType switch
                            {
                                0x03 => Str(value),
                                0x01 or 0x10 or 0x11 or 0x12 => Typed(dataType, value),
                                _ => raw != 0xFFFFFFFF ? Str(raw) : null,
                            };
                            attributes.Add((attrName, text));
                        }
                        manifest.Element(name, attributes);
                        break;
                }
                pos += size;
            }
        }

        /// <summary>A value that is no string, as Android's own tools write it: a reference, a number or a truth value.</summary>
        [FormatIdentifiers]
        private static string Typed(byte type, uint value) => type switch
        {
            0x01 => $"@0x{value:X8}",
            0x11 => $"0x{value:X}",
            0x12 => value != 0 ? "true" : "false",
            _ => ((int)value).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        private static string[] StringPool(ReadOnlySpan<byte> chunk, CancellationToken ct)
        {
            if (chunk.Length < 28) return [];
            uint declaredCount = BinaryPrimitives.ReadUInt32LittleEndian(chunk[8..]);
            if (declaredCount > 200_000) throw Fault.New<InvalidDataException>(InspectMsg.AndroidStringPoolTooManyEntriesText);
            int count = (int)declaredCount;
            bool utf8 = (BinaryPrimitives.ReadUInt32LittleEndian(chunk[16..]) & 0x100) != 0;
            long start = BinaryPrimitives.ReadUInt32LittleEndian(chunk[20..]);
            int headerSize = BinaryPrimitives.ReadUInt16LittleEndian(chunk[2..]);
            if (headerSize < 28 || start > chunk.Length || (long)headerSize + count * 4L > start)
                throw Fault.New<InvalidDataException>(InspectMsg.AndroidStringPoolOffsetsDamagedText);
            var result = new string[count];
            Array.Fill(result, string.Empty);
            var decoded = new Dictionary<int, string>();
            long decodedChars = 0;
            for (int i = 0; i < count; i++)
            {
                if ((i & 255) == 0) ct.ThrowIfCancellationRequested();
                int offsetAt = headerSize + i * 4;
                long at = start + BinaryPrimitives.ReadUInt32LittleEndian(chunk[offsetAt..]);
                if (at >= chunk.Length) throw Fault.New<InvalidDataException>(InspectMsg.AndroidStringOffsetOutsidePoolText);
                if (!decoded.TryGetValue((int)at, out string? value))
                {
                    value = utf8 ? Utf8(chunk[(int)at..]) : Utf16(chunk[(int)at..]);
                    decodedChars += value.Length;
                    if (decodedChars > MaxManifest) throw Fault.New<InvalidDataException>(InspectMsg.AndroidStringPoolExceedsTextBudgetText);
                    decoded.Add((int)at, value);
                }
                result[i] = value;
            }
            return result;
        }

        private static string Utf16(ReadOnlySpan<byte> s)
        {
            if (s.Length < 2) return string.Empty;
            int length = BinaryPrimitives.ReadUInt16LittleEndian(s);
            int at = 2;
            if ((length & 0x8000) != 0 && s.Length >= 4)
            {
                length = ((length & 0x7FFF) << 16) | BinaryPrimitives.ReadUInt16LittleEndian(s[2..]);
                at = 4;
            }
            int bytes = Math.Min(length * 2, s.Length - at);
            return Printable(Encoding.Unicode.GetString(s.Slice(at, Math.Max(0, bytes))));
        }

        private static string Utf8(ReadOnlySpan<byte> s)
        {
            int at = 0;
            int Length(ReadOnlySpan<byte> b)
            {
                if (at >= b.Length) return 0;
                int v = b[at++];
                if ((v & 0x80) != 0 && at < b.Length) v = ((v & 0x7F) << 8) | b[at++];
                return v;
            }
            Length(s); // UTF-16 length
            int bytes = Length(s);
            return Printable(Encoding.UTF8.GetString(s.Slice(at, Math.Max(0, Math.Min(bytes, s.Length - at)))));
        }
    }

    /// <summary>The protocol-buffer XML of App Bundles (aapt2's XmlNode, read without a schema library).</summary>
    internal static class ProtoXml
    {
        private const int MaxFields = 100_000;
        private const long MaxFieldBytes = 32L * 1024 * 1024;

        public static void Parse(byte[] data, Manifest manifest, CancellationToken ct)
        {
            int nodes = 100_000, fields = MaxFields;
            long fieldBytes = MaxFieldBytes;
            Node(data.AsMemory(), manifest, 0, ref nodes, ref fields, ref fieldBytes, ct);
        }

        private static void Node(ReadOnlyMemory<byte> node, Manifest manifest, int depth, ref int nodes, ref int fields, ref long fieldBytes, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (depth > 64 || --nodes < 0) throw Fault.New<InvalidDataException>(InspectMsg.AndroidManifestExceedsNodeBudgetText);
            foreach (var (field, value) in Fields(node, ref fields, ref fieldBytes, ct))
                if (field == 1) Element(value, manifest, depth, ref nodes, ref fields, ref fieldBytes, ct);
        }

        private static void Element(ReadOnlyMemory<byte> element, Manifest manifest, int depth, ref int nodes, ref int fields, ref long fieldBytes, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string name = string.Empty;
            var attributes = new List<(string, string?)>();
            var elementFields = Fields(element, ref fields, ref fieldBytes, ct);
            foreach (var (field, value) in elementFields)
            {
                if (field == 3) name = Printable(Encoding.UTF8.GetString(value.Span));
                else if (field == 4)
                {
                    string attrName = string.Empty;
                    string? attrValue = null;
                    foreach (var (f, v) in Fields(value, ref fields, ref fieldBytes, ct))
                    {
                        if (f == 2) attrName = Printable(Encoding.UTF8.GetString(v.Span));
                        else if (f == 3) attrValue = Printable(Encoding.UTF8.GetString(v.Span));
                    }
                    attributes.Add((attrName, attrValue));
                }
            }
            manifest.Element(name, attributes);
            foreach (var (field, value) in elementFields)
                if (field == 5) Node(value, manifest, depth + 1, ref nodes, ref fields, ref fieldBytes, ct);
        }

        /// <summary>The length-delimited fields of a message (other wire types are skipped).</summary>
        private static List<(int Field, ReadOnlyMemory<byte> Value)> Fields(ReadOnlyMemory<byte> message, ref int fields, ref long fieldBytes, CancellationToken ct)
        {
            var list = new List<(int, ReadOnlyMemory<byte>)>();
            int at = 0;
            while (at < message.Length)
            {
                if (--fields < 0) throw Fault.New<InvalidDataException>(InspectMsg.AndroidManifestTooManyFieldsText);
                if ((fields & 255) == 0) ct.ThrowIfCancellationRequested();
                ulong key = Varint(message.Span, ref at);
                int field = (int)(key >> 3), wire = (int)(key & 7);
                switch (wire)
                {
                    case 0: Varint(message.Span, ref at); break;
                    case 1: at += 8; break;
                    case 5: at += 4; break;
                    case 2:
                        ulong length = Varint(message.Span, ref at);
                        if (length > (ulong)(message.Length - at)) return list;
                        if ((long)length > fieldBytes) throw Fault.New<InvalidDataException>(InspectMsg.AndroidManifestExceedsByteBudgetText);
                        fieldBytes -= (long)length;
                        list.Add((field, message.Slice(at, (int)length)));
                        at += (int)length;
                        break;
                    default: return list;
                }
            }
            return list;
        }

        private static ulong Varint(ReadOnlySpan<byte> b, ref int at)
        {
            ulong value = 0;
            for (int shift = 0; shift < 64 && at < b.Length; shift += 7)
            {
                byte x = b[at++];
                value |= (ulong)(x & 0x7F) << shift;
                if ((x & 0x80) == 0) return value;
            }
            return value;
        }
    }

    private static string Printable(string s) => new(s.Select(c => char.IsControl(c) ? '?' : c).ToArray());
}

/// <summary>A read-only, seekable stream over content (for parsers that need a Stream).</summary>
internal sealed class ContentStream(IContentSource source) : Stream
{
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => source.Length;

    public override long Position
    {
        get => _position;
        set => _position = Math.Max(0, value);
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int n = source.Read(_position, buffer);
        if (n > 0) _position += n;
        return Math.Max(0, n);
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => Length + offset,
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
