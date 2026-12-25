using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using FileCat.Core.Jobs;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using static FileCat.Core.Inspect.ReportValues;

namespace FileCat.Core.Inspect;

/// <summary>
/// Portable Executable (PE/COFF) inspector (plan §16.1), as deep as Salamander's PE Viewer: a summary first (architecture,
/// security features, signature presence, version, the .NET assembly), then the file and optional headers, data
/// directories, sections, imports with hints (delay-loaded ones too), exports by ordinal, the resource tree, the manifest's
/// text, the debug directory, load configuration, thread-local storage, and relocations. A static parser: the file is
/// never loaded as a module, every table is read within limits, and a present signature is reported as present, not as
/// verified or trusted.
/// </summary>
public static partial class PeInspector
{
    private const int MaxSections = 96;
    private const int MaxImports = 2000;
    private const int MaxFunctionsPerImport = 10_000;
    private const int MaxImportEntries = 200_000; // counted across all libraries: a hostile table cannot make counting slow
    private const int MaxListed = 20_000; // imported and exported names shown, each
    private const int MaxResources = 5_000;
    private const int MaxResourceEntries = 25_000;
    private const int MaxResourceNameChars = 1 << 20;
    private const int MaxResource = 64 * 1024;
    private const int MaxMetadata = 64 << 20;
    private const int MaxMetadataRows = 1_000;

    private readonly record struct Section(string Name, uint Va, uint VSize, uint RawSize, uint RawPtr, uint Flags);

    /// <summary>The image being read: its sections map addresses to file offsets.</summary>
    private sealed class Image(ContentReader reader, bool pe64, ulong imageBase, uint headersSize, List<Section> sections)
    {
        public ContentReader R { get; } = reader;
        public bool Pe64 { get; } = pe64;
        public ulong ImageBase { get; } = imageBase;
        public List<Section> Sections { get; } = sections;

        /// <summary>The file offset of an address, or -1 when no section holds it in the file.</summary>
        public long Offset(uint rva)
        {
            foreach (var s in Sections)
            {
                uint size = Math.Max(s.VSize, s.RawSize);
                if (rva >= s.Va && rva - s.Va < size) return rva - s.Va < s.RawSize ? s.RawPtr + (long)(rva - s.Va) : -1;
            }
            // Before the first section, addresses are the headers' own offsets.
            return rva < headersSize ? rva : -1;
        }

        public string? SectionOf(uint rva) =>
            Sections.FirstOrDefault(s => rva >= s.Va && rva - s.Va < Math.Max(s.VSize, s.RawSize)) is { Name: not null } s && (s.VSize | s.RawSize) != 0 ? s.Name : null;

        public LocalizedText Text(uint rva, int max = 256) => Offset(rva) is var at and >= 0 ? Outside(R.AsciiZ(at, max)) : InspectMsg.UnreadableText;

        /// <summary>A virtual address (as TLS and load configuration store them) as an address relative to the image.</summary>
        public uint? Rva(ulong va) => va >= ImageBase && va - ImageBase <= uint.MaxValue ? (uint)(va - ImageBase) : null;

        public byte[] Read(uint rva, int count) => Offset(rva) is var at and >= 0 ? R.Read(at, count) : [];
    }

    public static InspectionReport? Inspect(IContentSource source, CancellationToken ct)
    {
        var r = new ContentReader(source);
        var dos = r.Read(0, 64);
        if (dos.Length < 64 || dos[0] != 'M' || dos[1] != 'Z') return null;
        var warnings = new List<LocalizedText>();
        var sections = new List<InspectionSection>();
        uint lfanew = U32(dos, 0x3C);
        if (lfanew < 64 || r.Length >= 0 && lfanew + 24 > r.Length || lfanew > 16 * 1024 * 1024)
            return new InspectionReport(Inspect2Msg.DosExecutableReportText, [], [Inspect2Msg.PeHeaderOffsetOutsideFileText]);
        var nt = r.Read(lfanew, 24 + 240);
        if (nt.Length < 24 || nt[0] != 'P' || nt[1] != 'E' || nt[2] != 0 || nt[3] != 0)
            return new InspectionReport(Inspect2Msg.DosExecutableReportText, [], [Inspect2Msg.NoPeSignatureText]);

        ushort machine = U16(nt, 4), count = U16(nt, 6), optionalSize = U16(nt, 20), characteristics = U16(nt, 22);
        uint stamp = U32(nt, 8);
        var fileHeader = new InspectionSection(Inspect2Msg.FileHeaderText, [
            (InspectMsg.MachineText, InspectMsg.ValueWithMeaningText(Code($"0x{machine:X4}"), Machine(machine))),
            (Inspect2Msg.NumberOfSectionsText, Count(count)),
            (InspectMsg.TimeDateStampText, Stamp(stamp)),
            (Inspect2Msg.PointerToSymbolTableText, Code($"0x{U32(nt, 12):X8}")),
            (Inspect2Msg.NumberOfSymbolsText, Count(U32(nt, 16))),
            (Inspect2Msg.SizeOfOptionalHeaderText, InspectMsg.ValueWithMeaningText(Code($"0x{optionalSize:X4}"), Count(optionalSize))),
            (Inspect2Msg.CharacteristicsText, Flags<PeFileFlag>(characteristics, 4, Inspect2Msg.PeFileFlagNameText)),
        ]);
        var header = new List<InspectionField>
        {
            (Inspect2Msg.ArchitectureText, Machine(machine)),
            (InspectMsg.KindText, (characteristics & 0x2000) != 0 ? Inspect2Msg.DllKindText : (characteristics & 0x0002) != 0 ? Inspect2Msg.ExecutableKindText : Inspect2Msg.ObjectOrDamagedImageText),
            (Inspect2Msg.TimestampFieldText, stamp == 0 ? Plain(0)
                : stamp < 0x80000000 ? InspectMsg.ValueWithMeaningText(Date(stamp), Inspect2Msg.ReproducibleBuildsStoreHashText)
                : InspectMsg.ValueWithMeaningText(Code($"0x{stamp:X8}"), Inspect2Msg.NotPlausibleDateText)),
        };
        if ((characteristics & 0x0020) != 0) header.Add((Inspect2Msg.LargeAddressAwareText, InspectMsg.YesText));
        ushort magic = optionalSize >= 2 ? U16(nt, 24) : (ushort)0;
        bool pe64 = magic == 0x20B;
        if (magic is not (0x10B or 0x20B))
        {
            warnings.Add(Inspect2Msg.OptionalHeaderMissingText);
            sections.Add(new InspectionSection(InspectMsg.HeaderText, header));
            sections.Add(fileHeader);
            return new InspectionReport(Inspect2Msg.PeImageReportText, sections, warnings);
        }
        var opt = nt.AsSpan(24).ToArray();
        ulong imageBase = pe64 ? U64(opt, 24) : U32(opt, 28);
        ushort subsystem = U16(opt, 68), dll = U16(opt, 70);
        header.Add((InspectMsg.FormatText, InspectMsg.ValueWithMeaningText(Code(pe64 ? "PE32+" : "PE32"), InspectMsg.BitWidthText(pe64 ? 64 : 32))));
        header.Add((Inspect2Msg.SubsystemText, Subsystem(subsystem)));
        header.Add((Inspect2Msg.EntryPointRvaText, Code($"0x{U32(opt, 16):X8}")));
        header.Add((Inspect2Msg.ImageBaseText, Code(pe64 ? $"0x{imageBase:X16}" : $"0x{imageBase:X8}")));
        header.Add((Inspect2Msg.ImageSizeText, Bytes(U32(opt, 56))));
        header.Add((Inspect2Msg.OsVersionRequiredText, Code($"{U16(opt, 40)}.{U16(opt, 42)}")));

        int dirCount = (int)Math.Min(16, U32(opt, pe64 ? 108 : 92));
        int dirBase = pe64 ? 112 : 96;
        var dirs = new (uint Rva, uint Size)[16];
        for (int i = 0; i < dirCount && dirBase + i * 8 + 8 <= opt.Length; i++) dirs[i] = (U32(opt, dirBase + i * 8), U32(opt, dirBase + i * 8 + 4));

        // Sections: also the map from addresses to file offsets.
        var table = new List<Section>();
        long sectionTable = lfanew + 24 + optionalSize;
        if (count > MaxSections) warnings.Add(InspectMsg.HeaderDeclaresSectionsText(count, MaxSections));
        var raw = r.Read(sectionTable, Math.Min((int)count, MaxSections) * 40);
        for (int i = 0; i + 40 <= raw.Length; i += 40)
        {
            string name = Encoding.ASCII.GetString(raw, i, 8).TrimEnd('\0');
            table.Add(new Section(Printable(name), U32(raw, i + 12), U32(raw, i + 8), U32(raw, i + 16), U32(raw, i + 20), U32(raw, i + 36)));
        }
        if (table.Count < Math.Min((int)count, MaxSections)) warnings.Add(Inspect2Msg.SectionTableCutOffText);
        foreach (var s in table)
        {
            if (r.Length >= 0 && s.RawSize > 0 && (long)s.RawPtr + s.RawSize > r.Length) warnings.Add(Inspect2Msg.SectionExtendsPastEndFileText(s.Name));
            if ((s.Flags & 0x20000000) != 0 && (s.Flags & 0x80000000) != 0) warnings.Add(Inspect2Msg.SectionWritableAndExecutableText(s.Name));
        }
        var img = new Image(r, pe64, imageBase, U32(opt, 60), table);
        ct.ThrowIfCancellationRequested();
        var rich = RichHeader(r, lfanew, warnings, out var builtWith);
        if (builtWith is not null) header.Add((InspectMsg.BuiltWithText, InspectMsg.ValueWithMeaningText(builtWith, Inspect2Msg.FromRichHeaderText)));
        if (Packer(table.Select(s => s.Name)) is { } packer) header.Add((Inspect2Msg.PackedOrProtectedText, InspectMsg.ValueWithMeaningText(packer, Inspect2Msg.FromSectionNamesText)));
        var signature = dirs[4].Size > 0 ? ReadSignature(r, dirs[4], warnings) : null;
        var whole = ReadWholeFile(r, lfanew + 24 + 64, lfanew + 24 + (pe64 ? 144 : 128), U32(opt, 60), table, dirs[4],
            signature?.Algorithm ?? System.Security.Cryptography.HashAlgorithmName.SHA256, ct);
        // Where the program starts: a packer often starts outside the code, in a section not marked executable.
        uint entry = U32(opt, 16);
        if (entry != 0)
        {
            var at = table.FirstOrDefault(s => entry >= s.Va && entry - s.Va < Math.Max(s.VSize, s.RawSize));
            if (at.Name is null && table.Count > 0) warnings.Add(Inspect2Msg.EntryPointOutsideSectionsText);
            else if (at.Name is not null && (at.Flags & 0x20000000) == 0) warnings.Add(Inspect2Msg.EntryPointInSectionNotExecutableText(at.Name));
        }
        for (int i = 0; i < table.Count && whole is not null; i++)
            if (whole.Entropy[i] is >= 7.2 and var random && (table[i].Flags & 0x20000000) != 0)
                warnings.Add(Inspect2Msg.SectionExecutableNearlyRandomText(table[i].Name, random));

        // Data appended after the image (an installer's payload, a self-extracting archive's data).
        long imageEnd = table.Count == 0 ? 0 : table.Max(s => (long)s.RawPtr + s.RawSize);
        long certEnd = dirs[4].Size > 0 ? (long)dirs[4].Rva + dirs[4].Size : 0;
        if (r.Length > 0 && imageEnd > 0 && r.Length > Math.Max(imageEnd, certEnd) && certEnd <= imageEnd)
            header.Add((Inspect2Msg.AppendedDataOverlayText, InspectMsg.SizeAtAddressText(r.Length - imageEnd, $"0x{imageEnd:X}")));

        ct.ThrowIfCancellationRequested();
        var debug = dirs[6].Rva != 0 ? Debug(img, dirs[6], warnings) : null;
        var loadConfig = dirs[10].Rva != 0 ? LoadConfiguration(img, dirs[10], machine) : null;
        sections.Add(new InspectionSection(InspectMsg.HeaderText, header));
        sections.Add(new InspectionSection(InspectMsg.SecurityFeaturesText, SecurityFeatures(dll, pe64, machine, debug, loadConfig)));
        // The security directory holds a file offset, not an address.
        if (dirs[4].Size > 0)
        {
            var cert = r.Read(dirs[4].Rva, 8);
            LocalizedText kind = cert.Length < 8 ? Inspect2Msg.SignatureUnreadableText
                : U16(cert, 6) switch { 2 => Code("Authenticode (PKCS #7)"), 1 => Code("X.509"), var other => InspectMsg.UnknownTypeText(other) };
            var fields = new List<InspectionField>
            {
                (InspectMsg.StatusText, InspectMsg.SignaturePresentNotVerifiedText),
                (InspectMsg.KindText, kind),
                (InspectMsg.SizeText, Bytes(dirs[4].Size)),
            };
            if (signature is not null) fields.AddRange(signature.Fields);
            // The hash the signature covers, compared with the file's own: an edit after signing shows, trust does not.
            if (signature?.SignedHash is { } signed)
                fields.Add((InspectMsg.SignedHashMatchesFileText, whole?.Hash is not { } hash ? Inspect2Msg.HashNotComputedText(MaxWholeFile)
                    : hash.AsSpan().SequenceEqual(signed) ? Inspect2Msg.FileIsAsSignedText : Inspect2Msg.FileChangedAfterSigningText));
            sections.Add(new InspectionSection(InspectMsg.SignatureText, fields)
            {
                Children = signature is { Certificates.Count: > 0 } ? [SignedData.Section(signature.Certificates)] : [],
            });
        }
        else sections.Add(new InspectionSection(InspectMsg.SignatureText, [(InspectMsg.StatusText, Inspect2Msg.NoEmbeddedSignatureText)]));

        var resources = dirs[2].Rva != 0 ? ResourceLeaves(img, dirs[2].Rva, warnings, ct) : [];
        if (resources.FirstOrDefault(l => l.TypeId == 16) is { } versionLeaf && ReadLeaf(img, versionLeaf) is { } version && VersionInformation(version) is { } versionSection)
            sections.Add(versionSection);
        if (dirs[14].Rva != 0 && img.Offset(dirs[14].Rva) is var cli and >= 0 && r.Read(cli, 72) is { Length: >= 20 } cor)
            sections.Add(DotNet(img, cor, warnings, ct));
        if (resources.FirstOrDefault(l => l.TypeId == 24) is { } manifestLeaf && ReadLeaf(img, manifestLeaf) is { } manifest)
            sections.Add(Manifest(manifest));

        if (rich is not null) sections.Add(rich);
        sections.Add(DosHeader(r, dos, lfanew));
        sections.Add(fileHeader);
        sections.Add(OptionalHeader(opt, pe64, whole?.Checksum));
        sections.Add(new InspectionSection(Inspect2Msg.DataDirectoriesText, []) with
        {
            Table = new InspectionTable([Inspect2Msg.DirectoryText, InspectMsg.AddressText, InspectMsg.SizeText, Inspect2Msg.InSectionText],
                [.. dirs.Select((d, i) => new[] { Inspect2Msg.PeDirectoryNameText((PeDirectory)i), Code($"0x{d.Rva:X8}"), d.Size == 0 ? LocalizedText.Empty : Count(d.Size),
                    i == 4 || d.Rva == 0 ? LocalizedText.Empty : img.SectionOf(d.Rva) is { } holder ? Outside(holder) : Inspect2Msg.NoneShownText })]),
        });
        sections.Add(new InspectionSection(InspectMsg.SectionsTableText(table.Count), []) with
        {
            Table = new InspectionTable([InspectMsg.NameText, InspectMsg.AddressText, Inspect2Msg.VirtualSizeText, InspectMsg.FileOffsetText, InspectMsg.FileSizeText, Inspect2Msg.AccessText,
                    Inspect2Msg.EntropyText, Inspect2Msg.CharacteristicsText],
                [.. table.Select((s, i) => new[] { s.Name.Length == 0 ? InspectMsg.NoNameText : Outside(s.Name), Code($"0x{s.Va:X8}"), Count(s.VSize), Code($"0x{s.RawPtr:X8}"), Count(s.RawSize), SectionAccess(s.Flags),
                    whole?.Entropy[i] is double e ? LocalizedText.Of(MessageArg.Number(e, NumberStyle.Fixed2)) : LocalizedText.Empty, SectionFlags(s.Flags) })]),
        });
        int listed = MaxListed;
        if (dirs[1].Rva != 0) sections.Add(Imports(img, dirs[1].Rva, warnings, ref listed, ct));
        if (dirs[13].Rva != 0) sections.Add(DelayImports(img, dirs[13].Rva, warnings, ref listed, ct));
        if (dirs[11].Rva != 0 && BoundImports(img, dirs[11]) is { } bound) sections.Add(bound);
        if (dirs[0].Rva != 0) sections.Add(Exports(img, dirs[0], warnings, ct));
        if (resources.Count > 0) sections.Add(Resources(img, resources));
        if (debug is not null) sections.Add(debug);
        if (loadConfig is not null) sections.Add(loadConfig);
        if (dirs[9].Rva != 0 && Tls(img, dirs[9].Rva) is { } tls) sections.Add(tls);
        if (dirs[5].Rva != 0 || dirs[3].Size != 0) sections.Add(RelocationsAndExceptions(img, dirs[5], dirs[3], machine, ct));
        string format = PeFormat(pe64);
        return new InspectionReport((characteristics & 0x2000) != 0 ? Inspect2Msg.PeDllReportText(format, Machine(machine)) : Inspect2Msg.PeExecutableReportText(format, Machine(machine)), sections, warnings);
    }

    // ---- Headers ------------------------------------------------------------------------------------------------------

    private static InspectionSection OptionalHeader(byte[] o, bool pe64, uint? computed)
    {
        uint stored = U32(o, 64);
        var number = Code($"0x{stored:X8}");
        LocalizedText checksum = (stored, computed) switch
        {
            (0, null) => InspectMsg.ValueWithMeaningText(Plain(0), Inspect2Msg.NotSetText),
            (0, uint c) => InspectMsg.ValueWithMeaningText(Plain(0), Inspect2Msg.NotSetFileWouldBeText($"0x{c:X8}")),
            (_, null) => number,
            (_, uint c) when c == stored => InspectMsg.ValueWithMeaningText(number, Inspect2Msg.MatchesFileText),
            (_, uint c) => InspectMsg.ValueWithMeaningText(number, Inspect2Msg.ChangedAfterLinkingText($"0x{c:X8}")),
        };
        LocalizedText Size(ulong v) => InspectMsg.ValueWithMeaningText(Code($"0x{v:X8}"), Count(v));
        LocalizedText Word(int at) => pe64 ? Size(U64(o, at)) : Size(U32(o, at));
        var fields = new List<InspectionField>
        {
            (InspectMsg.MagicText, InspectMsg.ValueWithMeaningText(Code($"0x{U16(o, 0):X4}"), Code(PeFormat(pe64)))),
            (Inspect2Msg.LinkerVersionText, Code($"{U8(o, 2)}.{U8(o, 3)}")),
            (Inspect2Msg.SizeOfCodeText, Size(U32(o, 4))),
            (Inspect2Msg.SizeOfInitializedDataText, Size(U32(o, 8))),
            (Inspect2Msg.SizeOfUninitializedDataText, Size(U32(o, 12))),
            (Inspect2Msg.AddressOfEntryPointText, Code($"0x{U32(o, 16):X8}")),
            (Inspect2Msg.BaseOfCodeText, Code($"0x{U32(o, 20):X8}")),
        };
        if (!pe64) fields.Add((Inspect2Msg.BaseOfDataText, Code($"0x{U32(o, 24):X8}")));
        fields.AddRange([
            (Inspect2Msg.ImageBaseText, Code(pe64 ? $"0x{U64(o, 24):X16}" : $"0x{U32(o, 28):X8}")),
            (Inspect2Msg.SectionAlignmentText, Size(U32(o, 32))),
            (Inspect2Msg.FileAlignmentText, Size(U32(o, 36))),
            (Inspect2Msg.OperatingSystemVersionText, Code($"{U16(o, 40)}.{U16(o, 42)}")),
            (Inspect2Msg.ImageVersionText, Code($"{U16(o, 44)}.{U16(o, 46)}")),
            (Inspect2Msg.SubsystemVersionText, Code($"{U16(o, 48)}.{U16(o, 50)}")),
            (Inspect2Msg.Win32VersionValueText, Code($"0x{U32(o, 52):X8}")),
            (Inspect2Msg.SizeOfImageText, Size(U32(o, 56))),
            (Inspect2Msg.SizeOfHeadersText, Size(U32(o, 60))),
            (InspectMsg.ChecksumText, checksum),
            (Inspect2Msg.SubsystemText, InspectMsg.ValueWithMeaningText(Plain(U16(o, 68)), Subsystem(U16(o, 68)))),
            (Inspect2Msg.DllCharacteristicsText, Flags<PeDllFlag>(U16(o, 70), 4, Inspect2Msg.PeDllFlagNameText)),
            (Inspect2Msg.SizeOfStackReserveText, Word(72)),
            (Inspect2Msg.SizeOfStackCommitText, Word(pe64 ? 80 : 76)),
            (Inspect2Msg.SizeOfHeapReserveText, Word(pe64 ? 88 : 80)),
            (Inspect2Msg.SizeOfHeapCommitText, Word(pe64 ? 96 : 84)),
            (Inspect2Msg.LoaderFlagsText, Code($"0x{U32(o, pe64 ? 104 : 88):X8}")),
            (Inspect2Msg.NumberOfDataDirectoriesText, Count(U32(o, pe64 ? 108 : 92))),
        ]);
        return new InspectionSection(Inspect2Msg.OptionalHeaderText, fields);
    }

    /// <summary>"0x0022 (executable image, large address aware)": the value and the names of its flags, the lowest bit first.</summary>
    private static LocalizedText Flags<T>(uint value, int digits, Func<T, LocalizedText> nameOf) where T : struct, Enum
    {
        var names = new List<LocalizedText>();
        uint unknown = value;
        foreach (var flag in Enum.GetValues<T>())
        {
            uint bit = Convert.ToUInt32(flag, CultureInfo.InvariantCulture);
            if ((value & bit) != 0) names.Add(nameOf(flag));
            unknown &= ~bit;
        }
        if (unknown != 0) names.Add(Inspect2Msg.UnknownBitsText($"0x{unknown:X}"));
        var number = Code("0x" + value.ToString("X" + digits, CultureInfo.InvariantCulture));
        return names.Count > 0 ? InspectMsg.ValueWithMeaningText(number, Fmt.List(names, ListKind.Plain)) : number;
    }

    private static LocalizedText Stamp(uint stamp) => stamp == 0 ? Plain(0)
        : InspectMsg.ValueWithMeaningText(Code($"0x{stamp:X8}"),
            stamp == 0xFFFFFFFF ? Inspect2Msg.BoundStampText : stamp < 0x80000000 ? Date(stamp) : Inspect2Msg.NotDateReproducibleBuildHashText);

    /// <summary>The stamp of a library that a program imports: 0 when its functions are not looked up yet.</summary>
    private static LocalizedText ImportStamp(uint stamp) => stamp == 0 ? InspectMsg.ValueWithMeaningText(Plain(0), Inspect2Msg.NotBoundText) : Stamp(stamp);

    private static LocalizedText Date(uint stamp) => Code(DateTimeOffset.FromUnixTimeSeconds(stamp).ToString("u", CultureInfo.InvariantCulture));

    private static List<InspectionField> SecurityFeatures(ushort f, bool pe64, ushort machine, InspectionSection? debug, InspectionSection? loadConfig)
    {
        LocalizedText Yes(bool on) => on ? InspectMsg.YesText : InspectMsg.NoText;
        var list = new List<InspectionField>
        {
            (Inspect2Msg.AddressSpaceRandomizationAslrText, Yes((f & 0x40) != 0)),
            (Inspect2Msg.DataExecutionPreventionNxText, Yes((f & 0x100) != 0)),
            (Inspect2Msg.ControlFlowGuardText, Yes((f & 0x4000) != 0)),
        };
        if (pe64) list.Add((Inspect2Msg.HighEntropyAslrText, Yes((f & 0x20) != 0)));
        if (machine is 0x8664 or 0xA641 or 0xAA64 && debug?.Fields.FirstOrDefault(x => x.Key == InspectionSection.Keys.ShadowStackCet) is { Key: not null } cet) list.Add(cet);
        if (machine == 0x14C)
        {
            LocalizedText? handlers = loadConfig?.Fields.FirstOrDefault(x => x.Key == InspectionSection.Keys.SafeExceptionHandlers).Value;
            list.Add((Inspect2Msg.SafeExceptionHandlersSafeSehText, (f & 0x400) != 0 ? Inspect2Msg.NotNeededNoExceptionHandlersText
                : handlers is not null ? InspectMsg.ValueWithMeaningText(InspectMsg.YesText, handlers) : InspectMsg.NoText));
        }
        if ((f & 0x400) != 0 && machine != 0x14C) list.Add((Inspect2Msg.ExceptionHandlersText, InspectMsg.ValueWithMeaningText(InspectMsg.NoneText, Code("NO_SEH"))));
        if ((f & 0x1000) != 0) list.Add((Inspect2Msg.AppContainerText, InspectMsg.YesText));
        if ((f & 0x80) != 0) list.Add((Inspect2Msg.IntegrityCheckText, Inspect2Msg.LoaderChecksSignatureText));
        return list;
    }

    // ---- Imports and exports ----------------------------------------------------------------------------------------

    private static InspectionSection Imports(Image img, uint rva, List<LocalizedText> warnings, ref int listed, CancellationToken ct)
    {
        var fields = new List<InspectionField>();
        var libraries = new List<InspectionSection>();
        long at = img.Offset(rva);
        if (at < 0)
        {
            warnings.Add(Inspect2Msg.ImportTableOutsideSectionsText);
            return new InspectionSection(Inspect2Msg.ImportsText, fields);
        }
        int budget = MaxImportEntries;
        for (int i = 0; i < MaxImports; i++)
        {
            ct.ThrowIfCancellationRequested();
            var d = img.R.Read(at + i * 20, 20);
            if (d.Length < 20 || d.All(b => b == 0)) break;
            uint names = U32(d, 0), stamp = U32(d, 4), forwarder = U32(d, 8), iat = U32(d, 16);
            var name = img.Text(U32(d, 12));
            var (functions, rows, capped) = Thunks(img, names != 0 ? names : iat, ref budget, ref listed);
            fields.Add((name, capped ? Inspect2Msg.FunctionsOrMoreText(functions) : Inspect2Msg.FunctionsText(functions)));
            libraries.Add(new InspectionSection(name, [
                (Inspect2Msg.ImportNameTableIntText, Code($"0x{names:X8}")),
                (Inspect2Msg.ImportAddressTableIatText, Code($"0x{iat:X8}")),
                (InspectMsg.TimeDateStampText, ImportStamp(stamp)),
                (Inspect2Msg.ForwarderChainText, forwarder == 0xFFFFFFFF ? InspectMsg.ValueWithMeaningText(InspectMsg.NoneText, Code("-1")) : Code($"0x{forwarder:X8}")),
            ]) with { Table = FunctionTable(rows, functions) });
            if (i == MaxImports - 1) warnings.Add(Inspect2Msg.MoreImportedLibrariesText(MaxImports));
        }
        return new InspectionSection(Inspect2Msg.ImportsFromLibrariesText(fields.Count), fields) { Children = libraries };
    }

    private static InspectionTable FunctionTable(List<LocalizedText[]> rows, int functions) => new([Inspect2Msg.HintText, Inspect2Msg.FunctionText], rows)
    {
        More = rows.Count < functions ? Inspect2Msg.MoreFunctionsNotListedText(functions - rows.Count) : null,
    };

    /// <summary>
    /// An import name table: hints and names, or ordinals. It ends with a zero entry and is read in blocks, within a
    /// per-library and a total limit; names are listed while <paramref name="listed"/> lasts.
    /// </summary>
    private static (int Count, List<LocalizedText[]> Rows, bool Capped) Thunks(Image img, uint rva, ref int budget, ref int listed)
    {
        var rows = new List<LocalizedText[]>();
        int functions = 0, width = img.Pe64 ? 8 : 4;
        long thunk = img.Offset(rva);
        while (thunk >= 0)
        {
            int take = Math.Min(512, Math.Min(MaxFunctionsPerImport - functions, budget));
            if (take <= 0) return (functions, rows, true);
            var block = img.R.Read(thunk + (long)functions * width, take * width);
            int entries = block.Length / width, k = 0;
            for (; k < entries; k++)
            {
                ulong value = img.Pe64 ? U64(block, k * width) : U32(block, k * width);
                if (value == 0) break;
                if (listed > 0)
                {
                    listed--;
                    bool ordinal = img.Pe64 ? (value & 0x8000000000000000) != 0 : (value & 0x80000000) != 0;
                    if (ordinal) rows.Add([LocalizedText.Empty, Inspect2Msg.OrdinalNumberText((ushort)value)]);
                    else
                    {
                        var byName = img.Read((uint)(value & 0x7FFFFFFF), 2 + 256);
                        rows.Add(byName.Length >= 3 ? [Plain(U16(byName, 0)), Outside(Ascii(byName.AsSpan(2)))] : [LocalizedText.Empty, InspectMsg.UnreadableText]);
                    }
                }
            }
            functions += k;
            budget -= k;
            if (k < take) break;
        }
        return (functions, rows, false);
    }

    private static InspectionSection DelayImports(Image img, uint rva, List<LocalizedText> warnings, ref int listed, CancellationToken ct)
    {
        var fields = new List<InspectionField>();
        var libraries = new List<InspectionSection>();
        long at = img.Offset(rva);
        if (at < 0)
        {
            warnings.Add(Inspect2Msg.DelayLoadImportTableOutsideSectionsText);
            return new InspectionSection(Inspect2Msg.DelayLoadImportsText, fields);
        }
        int budget = MaxImportEntries;
        for (int i = 0; i < MaxImports; i++)
        {
            ct.ThrowIfCancellationRequested();
            var d = img.R.Read(at + i * 32, 32);
            if (d.Length < 32 || d.All(b => b == 0)) break;
            // Old descriptors (attribute bit 0 clear) hold virtual addresses instead of relative ones.
            bool relative = (U32(d, 0) & 1) != 0;
            uint Address(int field)
            {
                uint value = U32(d, field);
                return relative || value == 0 ? value : img.Rva(value) ?? 0;
            }
            var name = img.Text(Address(4));
            var (functions, rows, capped) = Thunks(img, Address(16), ref budget, ref listed);
            fields.Add((name, capped ? Inspect2Msg.FunctionsOrMoreText(functions) : Inspect2Msg.FunctionsText(functions)));
            libraries.Add(new InspectionSection(name, [
                (Inspect2Msg.ImportNameTableIntText, Code($"0x{Address(16):X8}")),
                (Inspect2Msg.ImportAddressTableIatText, Code($"0x{Address(12):X8}")),
                (Inspect2Msg.ModuleHandleText, Code($"0x{Address(8):X8}")),
                (InspectMsg.TimeDateStampText, ImportStamp(U32(d, 28))),
            ]) with { Table = FunctionTable(rows, functions) });
        }
        return new InspectionSection(Inspect2Msg.DelayLoadImportsFromLibrariesText(fields.Count), fields) { Children = libraries };
    }

    private static InspectionSection Exports(Image img, (uint Rva, uint Size) dir, List<LocalizedText> warnings, CancellationToken ct)
    {
        var fields = new List<InspectionField>();
        var d = img.Read(dir.Rva, 40);
        if (d.Length < 40)
        {
            warnings.Add(Inspect2Msg.ExportTableOutsideSectionsText);
            return new InspectionSection(Inspect2Msg.ExportsText, fields);
        }
        uint functions = U32(d, 20), names = U32(d, 24), ordinalBase = U32(d, 16);
        fields.Add((InspectMsg.LibraryNameText, img.Text(U32(d, 12))));
        fields.Add((Inspect2Msg.FunctionsLabelText, InspectMsg.ValueWithMeaningText(Count(functions), Inspect2Msg.WithNamesText(names))));
        fields.Add((Inspect2Msg.OrdinalBaseText, Count(ordinalBase)));
        fields.Add((InspectMsg.TimeDateStampText, Stamp(U32(d, 4))));
        fields.Add((InspectMsg.VersionText, Code($"{U16(d, 8)}.{U16(d, 10)}")));
        // Names by ordinal: the name table and the ordinal table run side by side.
        int nameCount = (int)Math.Min(names, 100_000);
        var nameTable = img.Read(U32(d, 32), nameCount * 4);
        var ordinalTable = img.Read(U32(d, 36), nameCount * 2);
        var nameOf = new Dictionary<int, uint>();
        for (int i = 0; i * 4 + 4 <= nameTable.Length && i * 2 + 2 <= ordinalTable.Length; i++) nameOf.TryAdd(U16(ordinalTable, i * 2), U32(nameTable, i * 4));
        int listedCount = (int)Math.Min(functions, MaxListed);
        var addresses = img.Read(U32(d, 28), listedCount * 4);
        var rows = new List<LocalizedText[]>();
        bool forwarders = false;
        for (int i = 0; i * 4 + 4 <= addresses.Length; i++)
        {
            if (i % 1024 == 0) ct.ThrowIfCancellationRequested();
            uint address = U32(addresses, i * 4);
            if (address == 0) continue; // an unused ordinal
            // An address inside the export directory is a forwarder: "OTHER.Function".
            bool forwarded = address >= dir.Rva && address - dir.Rva < dir.Size;
            forwarders |= forwarded;
            rows.Add([Plain(ordinalBase + (uint)i), Code($"0x{address:X8}"), nameOf.TryGetValue(i, out var n) ? img.Text(n) : InspectMsg.NoNameText, forwarded ? img.Text(address) : LocalizedText.Empty]);
        }
        LocalizedText[] columns = [Inspect2Msg.OrdinalText, InspectMsg.AddressText, InspectMsg.NameText, .. forwarders ? [Inspect2Msg.ForwardedToText] : Array.Empty<LocalizedText>()];
        if (!forwarders) rows = [.. rows.Select(row => row[..3])];
        return new InspectionSection(Inspect2Msg.ExportsText, fields)
        {
            Table = new InspectionTable(columns, rows) { More = functions > MaxListed ? Inspect2Msg.MoreFunctionsNotListedText(functions - MaxListed) : null },
        };
    }

    // ---- Resources ----------------------------------------------------------------------------------------------------

    private sealed record ResourceLeaf(int TypeId, LocalizedText Type, LocalizedText Name, LocalizedText Language, uint DataRva, uint Size, uint CodePage);

    /// <summary>Every resource: type → name → language → data, read within limits and never around a loop.</summary>
    private static List<ResourceLeaf> ResourceLeaves(Image img, uint rva, List<LocalizedText> warnings, CancellationToken ct)
    {
        var leaves = new List<ResourceLeaf>();
        long root = img.Offset(rva);
        if (root < 0)
        {
            warnings.Add(Inspect2Msg.ResourceTableOutsideSectionsText);
            return leaves;
        }
        var seen = new HashSet<long>();
        int entriesLeft = MaxResourceEntries, nameCharsLeft = MaxResourceNameChars;
        bool truncated = false;
        List<(uint Name, uint Target)> Entries(long dir)
        {
            if (!seen.Add(dir)) return [];
            var head = img.R.Read(root + dir, 16);
            if (head.Length < 16) return [];
            int declared = Math.Min(U16(head, 12) + U16(head, 14), 4096);
            int n = Math.Min(declared, entriesLeft);
            if (n < declared) truncated = true;
            entriesLeft -= n;
            var raw = img.R.Read(root + dir + 16, n * 8);
            var list = new List<(uint, uint)>();
            for (int i = 0; i + 8 <= raw.Length; i += 8) list.Add((U32(raw, i), U32(raw, i + 4)));
            return list;
        }
        LocalizedText Name(uint name, Func<uint, LocalizedText> byId)
        {
            if ((name & 0x80000000) == 0) return byId(name);
            if (nameCharsLeft <= 0) { truncated = true; return Inspect2Msg.BudgetExceededText; }
            // A counted UTF-16 string at an offset from the resource root.
            var at = root + (name & 0x7FFFFFFF);
            var length = img.R.Read(at, 2);
            if (length.Length < 2) return InspectMsg.UnreadableText;
            var chars = img.R.Read(at + 2, Math.Min((int)U16(length, 0), 128) * 2);
            string value = Printable(Encoding.Unicode.GetString(chars));
            if (value.Length > nameCharsLeft) { truncated = true; return Inspect2Msg.BudgetExceededText; }
            nameCharsLeft -= value.Length;
            return Inspect2Msg.QuotedNameText(value);
        }
        foreach (var (typeName, typeTarget) in Entries(0))
        {
            ct.ThrowIfCancellationRequested();
            if (truncated) break;
            if ((typeTarget & 0x80000000) == 0) continue;
            int typeId = (typeName & 0x80000000) == 0 ? (int)typeName : -1;
            var type = Name(typeName, ResourceType);
            foreach (var (name, nameTarget) in Entries(typeTarget & 0x7FFFFFFF))
            {
                ct.ThrowIfCancellationRequested();
                if (truncated) break;
                var itemName = Name(name, id => Code($"#{id}"));
                var languages = (nameTarget & 0x80000000) != 0 ? Entries(nameTarget & 0x7FFFFFFF) : [(0u, nameTarget)];
                foreach (var (language, target) in languages)
                {
                    ct.ThrowIfCancellationRequested();
                    if (truncated) break;
                    if ((target & 0x80000000) != 0) continue;
                    var data = img.R.Read(root + target, 16);
                    if (data.Length < 16) continue;
                    leaves.Add(new ResourceLeaf(typeId, type, itemName, Name(language, Language), U32(data, 0), U32(data, 4), U32(data, 8)));
                    if (leaves.Count >= MaxResources)
                    {
                        warnings.Add(Inspect2Msg.MoreResourcesText(MaxResources));
                        return leaves;
                    }
                }
            }
        }
        if (truncated) warnings.Add(Inspect2Msg.ResourceTreeExceedsBudgetText);
        return leaves;
    }

    private static byte[]? ReadLeaf(Image img, ResourceLeaf leaf) =>
        leaf.Size == 0 || leaf.Size > MaxResource || img.Offset(leaf.DataRva) < 0 ? null : img.Read(leaf.DataRva, (int)leaf.Size);

    private static InspectionSection Resources(Image img, List<ResourceLeaf> leaves)
    {
        var fields = leaves.GroupBy(l => l.Type).Select(g => new InspectionField(g.Key, InspectMsg.CountAndSizeText(g.Count(), g.Sum(l => (long)l.Size)))).ToList();
        return new InspectionSection(Inspect2Msg.ResourcesText(leaves.Count), fields)
        {
            Table = new InspectionTable([InspectMsg.TypeText, InspectMsg.NameText, InspectMsg.LanguageText, InspectMsg.SizeText, InspectMsg.FileOffsetText],
                [.. leaves.Select(l => new[] { l.Type, l.Name, l.Language, Count(l.Size), img.Offset(l.DataRva) is var at and >= 0 ? Code($"0x{at:X8}") : Inspect2Msg.OutsideFileText })]),
        };
    }

    private static LocalizedText ResourceType(uint id) =>
        Enum.IsDefined((PeResourceType)id) ? Inspect2Msg.PeResourceTypeNameText((PeResourceType)id) : Code($"#{id}");

    /// <summary>"0409 (en-US)": a Windows language identifier and, where the system knows it, its culture.</summary>
    private static LocalizedText Language(uint id)
    {
        if (id == 0) return Inspect2Msg.NeutralLanguageText;
        var number = Code($"{id:X4}");
        return CultureName(id) is { } name ? InspectMsg.ValueWithMeaningText(number, Code(name)) : number;
    }

    private static string? CultureName(uint id)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo((int)id);
            return culture.Name.Length > 0 ? culture.Name : null;
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException) { return null; }
    }

    // ---- Version information and manifest -----------------------------------------------------------------------------

    /// <summary>A VS_VERSIONINFO block: its key, value, and where its children are.</summary>
    private readonly record struct Block(int Start, int End, int Type, string Key, int ValueStart, int ValueLength, int ChildrenStart);

    private static Block? ReadBlock(byte[] d, int at, int end)
    {
        if (at + 6 > end) return null;
        int length = U16(d, at), valueLength = U16(d, at + 2), type = U16(d, at + 4);
        if (length < 6) return null;
        int blockEnd = Math.Min(end, at + length);
        var key = new StringBuilder();
        int k = at + 6;
        for (; k + 1 < blockEnd; k += 2)
        {
            char c = (char)(d[k] | d[k + 1] << 8);
            if (c == '\0') break;
            if (key.Length < 64) key.Append(char.IsControl(c) ? '?' : c);
        }
        int valueStart = Align4(k + 2);
        // Text values count characters, binary ones bytes.
        int valueBytes = type == 1 ? valueLength * 2 : valueLength;
        return new Block(at, blockEnd, type, key.ToString(), valueStart, Math.Max(0, Math.Min(valueBytes, blockEnd - valueStart)), Align4(valueStart + valueBytes));
    }

    private static IEnumerable<Block> Children(byte[] d, Block parent)
    {
        int at = parent.ChildrenStart;
        for (int i = 0; i < 1000 && at < parent.End; i++)
        {
            if (ReadBlock(d, at, parent.End) is not { } child) yield break;
            yield return child;
            at = Align4(child.End);
        }
    }

    private static int Align4(int at) => (at + 3) & ~3;

    private static string BlockText(byte[] d, Block b)
    {
        var sb = new StringBuilder();
        for (int i = b.ValueStart; i + 1 < b.End && sb.Length < 1024; i += 2)
        {
            char c = (char)(d[i] | d[i + 1] << 8);
            if (c == '\0') break;
            sb.Append(char.IsControl(c) ? ' ' : c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>VS_VERSIONINFO: the fixed file information and every string table, as Salamander's PE Viewer shows them.</summary>
    private static InspectionSection? VersionInformation(byte[] data)
    {
        if (ReadBlock(data, 0, data.Length) is not { } root) return null;
        var fields = new List<InspectionField>();
        var children = new List<InspectionSection>();
        if (root.ValueLength >= 52 && U32(data, root.ValueStart) == 0xFEEF04BD)
        {
            var f = data.AsSpan(root.ValueStart, 52).ToArray();
            LocalizedText Version(int at) => Code($"{U32(f, at) >> 16}.{U32(f, at) & 0xFFFF}.{U32(f, at + 4) >> 16}.{U32(f, at + 4) & 0xFFFF}");
            uint flags = U32(f, 28) & U32(f, 24), os = U32(f, 32), type = U32(f, 36), subtype = U32(f, 40);
            fields.Add((Inspect2Msg.FileVersionText, Version(8)));
            fields.Add((Inspect2Msg.ProductVersionText, Version(16)));
            fields.Add((Inspect2Msg.FileFlagsText, Flags<PeVersionFlag>(flags, 8, Inspect2Msg.PeVersionFlagNameText)));
            fields.Add((Inspect2Msg.FileOsText, Enum.IsDefined((PeFileOs)os) ? Inspect2Msg.PeFileOsNameText((PeFileOs)os) : os == 0 ? InspectMsg.UnknownText : Code($"0x{os:X8}")));
            fields.Add((InspectMsg.FileTypeText, type switch
            {
                1 => Inspect2Msg.ApplicationFileText,
                2 => Inspect2Msg.DllFileText,
                3 => Inspect2Msg.DriverFileText(Enum.IsDefined((PeDriverKind)subtype) ? (PeDriverKind)subtype : PeDriverKind.Unspecified),
                4 => Inspect2Msg.FontFileText(Enum.IsDefined((PeFontKind)subtype) ? (PeFontKind)subtype : PeFontKind.Unspecified),
                5 => Inspect2Msg.VirtualDeviceFileText,
                7 => Inspect2Msg.StaticLibraryFileText,
                0 => InspectMsg.UnknownText,
                _ => Plain(type),
            }));
            ulong date = (ulong)U32(f, 44) << 32 | U32(f, 48);
            if (date != 0)
                fields.Add((Inspect2Msg.FileDateText, Code(date < (ulong)DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc((long)date).ToString("u", CultureInfo.InvariantCulture) : $"0x{date:X16}")));
        }
        foreach (var info in Children(data, root))
        {
            if (info.Key == "StringFileInfo")
            {
                foreach (var strings in Children(data, info))
                {
                    var values = Children(data, strings).Where(s => s.Key.Length > 0).Select(s => new InspectionField(Outside(Printable(s.Key)), Outside(BlockText(data, s)))).ToList();
                    var language = StringTableLanguage(strings.Key);
                    // The first table's strings are the file's own; other languages follow as their own sections.
                    if (fields.All(x => x.Key != InspectionSection.Keys.LanguageOfTheStrings))
                    {
                        fields.Add(new(Inspect2Msg.LanguageOfStringsText, language) { Key = InspectionSection.Keys.LanguageOfTheStrings });
                        fields.AddRange(values);
                    }
                    else children.Add(new InspectionSection(Inspect2Msg.StringsInLanguageText(language), values));
                }
            }
            else if (info.Key == "VarFileInfo")
            {
                foreach (var v in Children(data, info).Where(v => v.Key == "Translation"))
                {
                    var pairs = new List<LocalizedText>();
                    for (int i = v.ValueStart; i + 4 <= v.ValueStart + v.ValueLength && pairs.Count < 32; i += 4) pairs.Add(StringTableLanguage($"{U16(data, i):X4}{U16(data, i + 2):X4}"));
                    if (pairs.Count > 0) fields.Add((Inspect2Msg.TranslationsText, Fmt.Clauses([.. pairs])));
                }
            }
        }
        return fields.Count > 0 ? new InspectionSection(Inspect2Msg.VersionInformationText, fields) { Children = children } : null;
    }

    /// <summary>"040904B0": a language and a code page, as a string table's key names them.</summary>
    private static LocalizedText StringTableLanguage(string key)
    {
        if (key.Length != 8 || !uint.TryParse(key, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value)) return Outside(key);
        uint codePage = value & 0xFFFF, language = value >> 16;
        LocalizedText page = codePage switch { 1200 => Code("Unicode"), 0 => Inspect2Msg.NoCodePageText, 65001 => Code("UTF-8"), _ => Inspect2Msg.CodePageText(codePage) };
        LocalizedText culture = language == 0 ? Inspect2Msg.NeutralLanguageText : CultureName(language) is { } name ? Code(name) : Inspect2Msg.UnknownLanguageText(language.ToString("X4", CultureInfo.InvariantCulture));
        return InspectMsg.ValueWithMeaningText(Outside(key), Fmt.List([culture, page], ListKind.Plain));
    }

    private static InspectionSection Manifest(byte[] manifest)
    {
        string text = Encoding.UTF8.GetString(manifest).TrimStart('\uFEFF');
        // Linear time whatever the text: a manifest in a hostile file is attacker-controlled.
        var level = System.Text.RegularExpressions.Regex.Match(text, "requestedExecutionLevel[^>]*level\\s*=\\s*[\"']([A-Za-z]+)",
            System.Text.RegularExpressions.RegexOptions.NonBacktracking);
        var lines = (Indented(text) ?? text).Split('\n').Take(2000).Select(l => Printable(l.TrimEnd('\r', ' ', '\t'))).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return new InspectionSection(Inspect2Msg.ManifestText, [
            (Inspect2Msg.RequestedExecutionLevelText, level.Success ? Outside(level.Groups[1].Value) : Inspect2Msg.NotStatedRunsAsInvokerText),
            (InspectMsg.SizeText, Bytes((uint)manifest.Length)),
        ]) { Lines = [.. lines.Select(Outside)] };
    }

    /// <summary>
    /// XML laid out one element per line (manifests are often written on one long line), its names and prefixes as the
    /// file writes them; null when it does not parse. Hostile XML is safe here: document type definitions are refused,
    /// so nothing is fetched or expanded.
    /// </summary>
    private static string? Indented(string xml)
    {
        try
        {
            var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxResource * 2, IgnoreWhitespace = true };
            using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
            var text = new StringBuilder();
            using (var writer = System.Xml.XmlWriter.Create(text, new System.Xml.XmlWriterSettings { Indent = true, IndentChars = "  ", NewLineChars = "\n", ConformanceLevel = System.Xml.ConformanceLevel.Document }))
                writer.WriteNode(reader, defattr: false);
            return text.ToString();
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or InvalidOperationException or ArgumentException) { return null; }
    }

    // ---- .NET ---------------------------------------------------------------------------------------------------------

    private static InspectionSection DotNet(Image img, byte[] cor, List<LocalizedText> warnings, CancellationToken ct)
    {
        uint flags = U32(cor, 16), entry = U32(cor, 20);
        var fields = new List<InspectionField>
        {
            (Inspect2Msg.RuntimeHeaderText, Code($"{U16(cor, 4)}.{U16(cor, 6)}")),
            (Inspect2Msg.IlOnlyText, (flags & 1) != 0 ? InspectMsg.YesText : Inspect2Msg.NoContainsNativeCodeText),
            (Inspect2Msg.ThirtyTwoBitText, (flags & 2) != 0 ? Inspect2Msg.RequiredText : (flags & 0x20000) != 0 ? Inspect2Msg.PreferredText : Inspect2Msg.NotRequiredText),
            (Inspect2Msg.StrongNameSignedText, (flags & 8) != 0 ? Inspect2Msg.FlagSetNotVerifiedText : InspectMsg.NoText),
        };
        if (cor.Length >= 72 && U32(cor, 68) != 0) fields.Add((Inspect2Msg.PrecompiledReadyToRunText, Inspect2Msg.YesNativeCodeIncludedText));
        var children = new List<InspectionSection>();
        uint metadataRva = U32(cor, 8), metadataSize = U32(cor, 12);
        if (metadataSize > 0 && metadataSize <= MaxMetadata && img.Read(metadataRva, (int)metadataSize) is { Length: > 0 } metadata)
            Metadata(metadata, (flags & 0x10) != 0 ? null : entry, fields, children, warnings, ct);
        if ((flags & 0x10) != 0 && entry != 0) fields.Add((InspectMsg.EntryPointText, Inspect2Msg.NativeEntryPointText($"0x{entry:X8}")));
        return new InspectionSection(Code(".NET"), fields) { Children = children };
    }

    /// <summary>
    /// The assembly's metadata (read with System.Reflection.Metadata, nothing loaded): its identity, target framework,
    /// assembly attributes, referenced assemblies, resources, and the native libraries its methods call.
    /// </summary>
    private static void Metadata(byte[] metadata, uint? entryToken, List<InspectionField> fields, List<InspectionSection> children, List<LocalizedText> warnings, CancellationToken ct)
    {
        try
        {
            using var provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadata));
            var md = provider.GetMetadataReader();
            fields.Add((Inspect2Msg.MetadataVersionText, Outside(Printable(md.MetadataVersion))));
            var attributes = new List<(string Name, string Value)>();
            if (md.IsAssembly)
            {
                var assembly = md.GetAssemblyDefinition();
                fields.Add((Inspect2Msg.AssemblyText, Outside(Identity(md.GetString(assembly.Name), assembly.Version, md.GetString(assembly.Culture), KeyToken(md.GetBlobBytes(assembly.PublicKey))))));
                foreach (var handle in md.GetCustomAttributes(EntityHandle.AssemblyDefinition).Take(MaxMetadataRows))
                {
                    // One attribute that does not decode leaves the others.
                    try
                    {
                        if (StringAttribute(md, md.GetCustomAttribute(handle)) is { } attribute) attributes.Add(attribute);
                    }
                    catch (BadImageFormatException) { }
                }
                if (attributes.FirstOrDefault(a => a.Name == "TargetFramework").Value is { } framework) fields.Add((Inspect2Msg.TargetFrameworkText, AttributeValue(framework)));
            }
            var module = md.GetModuleDefinition();
            fields.Add((Inspect2Msg.ModuleText, Outside(Printable(md.GetString(module.Name)))));
            fields.Add((Inspect2Msg.ModuleVersionIdMvidText, Code(md.GetGuid(module.Mvid).ToString())));
            if (entryToken is uint token && token >> 24 == 0x06 && (token & 0xFFFFFF) is var row and > 0 && row <= md.MethodDefinitions.Count)
            {
                var main = md.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle((int)row));
                var type = md.GetTypeDefinition(main.GetDeclaringType());
                string ns = md.GetString(type.Namespace);
                fields.Add((InspectMsg.EntryPointText, Outside(Printable((ns.Length > 0 ? ns + "." : "") + md.GetString(type.Name) + "." + md.GetString(main.Name)))));
            }
            fields.Add((Inspect2Msg.TypesText, InspectMsg.ValueWithMeaningText(Count(md.TypeDefinitions.Count),
                Fmt.List([Inspect2Msg.MethodsText(md.MethodDefinitions.Count), Inspect2Msg.FieldsText(md.FieldDefinitions.Count)], ListKind.Plain))));
            if (attributes.Count > 0) children.Add(new InspectionSection(Inspect2Msg.AssemblyAttributesText, [.. attributes.Select(a => new InspectionField(Outside(a.Name), AttributeValue(a.Value)))]));

            ct.ThrowIfCancellationRequested();
            var references = md.AssemblyReferences.Take(MaxMetadataRows).Select(h =>
            {
                var reference = md.GetAssemblyReference(h);
                var key = md.GetBlobBytes(reference.PublicKeyOrToken);
                string? token = (reference.Flags & AssemblyFlags.PublicKey) != 0 ? KeyToken(key) : key.Length == 8 ? Convert.ToHexStringLower(key) : null;
                string culture = md.GetString(reference.Culture);
                return new[] { Outside(Printable(md.GetString(reference.Name))), Code(reference.Version.ToString()), culture.Length == 0 ? Inspect2Msg.NeutralLanguageText : Outside(Printable(culture)), Code(token ?? "null") };
            }).ToList();
            if (references.Count > 0)
                children.Add(new InspectionSection(Inspect2Msg.ReferencedAssembliesText(md.AssemblyReferences.Count), [])
                {
                    Table = new([InspectMsg.NameText, InspectMsg.VersionText, Inspect2Msg.CultureText, Inspect2Msg.PublicKeyTokenText], references),
                });

            var resources = md.ManifestResources.Take(MaxMetadataRows).Select(h =>
            {
                var resource = md.GetManifestResource(h);
                // An embedded resource has no implementation (a nil handle, whatever kind it says).
                LocalizedText where = resource.Implementation.IsNil ? Inspect2Msg.EmbeddedResourceText : resource.Implementation.Kind switch
                {
                    HandleKind.AssemblyFile => Inspect2Msg.ResourceInFileText(Printable(md.GetString(md.GetAssemblyFile((AssemblyFileHandle)resource.Implementation).Name))),
                    HandleKind.AssemblyReference => Inspect2Msg.ResourceInAssemblyText(Printable(md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)resource.Implementation).Name))),
                    _ => Inspect2Msg.EmbeddedResourceText,
                };
                bool shared = (resource.Attributes & ManifestResourceAttributes.VisibilityMask) == ManifestResourceAttributes.Public;
                return new[] { Outside(Printable(md.GetString(resource.Name))), shared ? Inspect2Msg.PublicResourceText : Inspect2Msg.PrivateResourceText, where };
            }).ToList();
            if (resources.Count > 0)
                children.Add(new InspectionSection(Inspect2Msg.ResourcesText(md.ManifestResources.Count), [])
                {
                    Table = new([InspectMsg.NameText, Inspect2Msg.VisibilityText, Inspect2Msg.WhereText], resources),
                });

            // Platform invoke: which native libraries the methods call, and how many functions of each.
            var calls = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int seen = 0;
            foreach (var handle in md.MethodDefinitions)
            {
                if (++seen % 4096 == 0) ct.ThrowIfCancellationRequested();
                var method = md.GetMethodDefinition(handle);
                if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
                var import = method.GetImport();
                if (import.Module.IsNil) continue;
                string library = Printable(md.GetString(md.GetModuleReference(import.Module).Name));
                calls[library] = calls.GetValueOrDefault(library) + 1;
            }
            if (calls.Count > 0)
                children.Add(new InspectionSection(Inspect2Msg.NativeLibrariesCalledText(calls.Count),
                    [.. calls.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).Take(MaxMetadataRows).Select(c => new InspectionField(Outside(c.Key), Inspect2Msg.FunctionsText(c.Value)))]));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Hostile or damaged metadata: said, never thrown.
            warnings.Add(Inspect2Msg.DotNetMetadataDamagedText(ErrorText.ForPeople(ex)));
        }
    }

    /// <summary>An attribute's text, the first 512 characters of a long one.</summary>
    private static LocalizedText AttributeValue(string value) => LocalizedText.Of(MessageArg.Text(value, 512));

    [FormatIdentifiers]
    private static string Identity(string name, Version version, string culture, string? token) =>
        $"{Printable(name)}, Version={version}, Culture={(culture.Length == 0 ? "neutral" : Printable(culture))}, PublicKeyToken={token ?? "null"}";

    /// <summary>A public key's token: the last eight bytes of its SHA-1 hash, reversed (an identifier, not a check).</summary>
    private static string? KeyToken(byte[] key)
    {
        if (key.Length == 0) return null;
        var hash = System.Security.Cryptography.SHA1.HashData(key);
        return Convert.ToHexStringLower([.. hash.AsSpan(hash.Length - 8).ToArray().Reverse()]);
    }

    /// <summary>An assembly attribute whose constructor takes one string ("AssemblyCompany", "Contoso"), or null.</summary>
    private static (string, string)? StringAttribute(MetadataReader md, CustomAttribute attribute)
    {
        StringHandle name;
        BlobHandle signature;
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MemberReference:
                var member = md.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                if (member.Parent.Kind != HandleKind.TypeReference) return null;
                name = md.GetTypeReference((TypeReferenceHandle)member.Parent).Name;
                signature = member.Signature;
                break;
            case HandleKind.MethodDefinition:
                var method = md.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor);
                name = md.GetTypeDefinition(method.GetDeclaringType()).Name;
                signature = method.Signature;
                break;
            default:
                return null;
        }
        var sig = md.GetBlobReader(signature);
        var header = sig.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method) return null;
        if (header.IsGeneric) sig.ReadCompressedInteger();
        if (sig.ReadCompressedInteger() != 1 || sig.ReadSignatureTypeCode() != SignatureTypeCode.Void || sig.ReadSignatureTypeCode() != SignatureTypeCode.String) return null;
        var value = md.GetBlobReader(attribute.Value);
        if (value.Length < 2 || value.ReadUInt16() != 1) return null;
        string? text = value.ReadSerializedString();
        string type = md.GetString(name);
        if (type.EndsWith("Attribute", StringComparison.Ordinal)) type = type[..^"Attribute".Length];
        return text is null ? null : (Printable(type), Printable(text));
    }

    // ---- Debug, load configuration, TLS, relocations ------------------------------------------------------------------

    private static InspectionSection? Debug(Image img, (uint Rva, uint Size) dir, List<LocalizedText> warnings)
    {
        long at = img.Offset(dir.Rva);
        if (at < 0)
        {
            warnings.Add(Inspect2Msg.DebugDirectoryOutsideSectionsText);
            return null;
        }
        var fields = new List<InspectionField>();
        var rows = new List<LocalizedText[]>();
        InspectionSection? contributions = null;
        for (int i = 0; i < Math.Min(dir.Size / 28, 32); i++)
        {
            var e = img.R.Read(at + i * 28L, 28);
            if (e.Length < 28) break;
            uint type = U32(e, 12), size = U32(e, 16), pointer = U32(e, 24);
            rows.Add([DebugType(type), Stamp(U32(e, 4)), Code($"{U16(e, 8)}.{U16(e, 10)}"), Count(size), Code($"0x{U32(e, 20):X8}"), Code($"0x{pointer:X8}")]);
            if (type == 2 && img.R.Read(pointer, (int)Math.Min(size, 1024)) is { Length: > 24 } cv && cv[0] == 'R' && cv[1] == 'S' && cv[2] == 'D' && cv[3] == 'S')
            {
                int end = Array.IndexOf(cv, (byte)0, 24);
                fields.Add((Inspect2Msg.SymbolsFileText, Outside(Printable(Encoding.UTF8.GetString(cv, 24, (end < 0 ? cv.Length : end) - 24)))));
                fields.Add((Inspect2Msg.SymbolsFileIdText, Inspect2Msg.SymbolsFileIdAndAgeText(new Guid(cv.AsSpan(4, 16)).ToString("B"), U32(cv, 20))));
            }
            else if (type == 16)
            {
                // The hash that replaces the timestamps of a reproducible build (its length, then the bytes).
                var repro = img.R.Read(pointer, (int)Math.Min(size, 256));
                fields.Add((Inspect2Msg.ReproducibleBuildText, repro.Length > 4 && U32(repro, 0) is var n and > 0 && n <= repro.Length - 4
                    ? Inspect2Msg.YesWithHashText(Convert.ToHexStringLower(repro.AsSpan(4, (int)n))) : InspectMsg.YesText));
            }
            else if (type == 17) fields.Add((Inspect2Msg.EmbeddedPortablePdbText, Bytes(size)));
            else if (type == 12 && img.R.Read(pointer, 20) is { Length: 20 } vc)
                // Object counts by compiler feature: how much of the code was built with /GS, /sdl, and guard checks.
                fields.Add((Inspect2Msg.CompilerFeaturesObjectsText, Fmt.List([Inspect2Msg.FeatureAndObjectsText("C/C++", U32(vc, 4)), Inspect2Msg.FeatureAndObjectsText("/GS", U32(vc, 8)),
                    Inspect2Msg.FeatureAndObjectsText("/sdl", U32(vc, 12)), Inspect2Msg.FeatureAndObjectsText("guard", U32(vc, 16)), Inspect2Msg.BeforeVisualCpp11Text(U32(vc, 0))], ListKind.Plain)));
            else if (type == 13 && Pogo(img.R.Read(pointer, (int)Math.Min(size, 256 * 1024))) is { } pogo) contributions = pogo;
            else if (type == 20 && img.R.Read(pointer, 4) is { Length: 4 } ex)
            {
                fields.Add(new(Inspect2Msg.ShadowStackCetText, (U32(ex, 0) & 1) != 0 ? InspectMsg.YesText : InspectMsg.NoText) { Key = InspectionSection.Keys.ShadowStackCet });
                fields.Add((Inspect2Msg.ExtendedDllCharacteristicsText, Flags<PeExtendedDllFlag>(U32(ex, 0), 8, Inspect2Msg.PeExtendedDllFlagNameText)));
            }
        }
        if (!fields.Any(f => f.Key == InspectionSection.Keys.ShadowStackCet))
            fields.Add(new(Inspect2Msg.ShadowStackCetText, InspectMsg.NoText) { Key = InspectionSection.Keys.ShadowStackCet });
        return new InspectionSection(Inspect2Msg.DebugText, fields)
        {
            Table = new InspectionTable([InspectMsg.TypeText, InspectMsg.TimeDateStampText, InspectMsg.VersionText, InspectMsg.SizeText, InspectMsg.AddressText, InspectMsg.FileOffsetText], rows),
            Children = contributions is null ? [] : [contributions],
        };
    }

    /// <summary>
    /// The POGO debug entry: the linker's list of what went into each section (".text$mn", ".rdata$zzzdbg"…), with
    /// addresses and sizes: a map of the image that few tools show.
    /// </summary>
    private static InspectionSection? Pogo(byte[] d)
    {
        if (d.Length < 8) return null;
        uint signature = U32(d, 0);
        // The kind is four letters, most significant first: LTCG, PGU, PGI, PGO, SPGO.
        string kind = new string([.. BitConverter.GetBytes(signature).Reverse().Where(b => b != 0).Select(b => b is >= 0x20 and < 0x7F ? (char)b : '?')]);
        var rows = new List<LocalizedText[]>();
        int at = 4;
        while (at + 9 <= d.Length && rows.Count < 2000)
        {
            uint rva = U32(d, at), size = U32(d, at + 4);
            int end = Array.IndexOf(d, (byte)0, at + 8);
            if (end < 0) break;
            rows.Add([Outside(Printable(Encoding.ASCII.GetString(d, at + 8, end - at - 8))), Code($"0x{rva:X8}"), Count(size)]);
            at = (end + 1 + 3) & ~3;
        }
        return rows.Count == 0 ? null : new InspectionSection(Inspect2Msg.LinkerSectionContributionsText(kind), [])
        {
            Table = new([Inspect2Msg.ContributionText, InspectMsg.AddressText, InspectMsg.SizeText], rows),
        };
    }

    private static LocalizedText DebugType(uint type) => type switch
    {
        1 => Code("COFF"),
        2 => Code("CodeView"),
        3 => Code("FPO"),
        9 => Code("Borland"),
        11 => Code("CLSID"),
        14 => Code("ILTCG"),
        15 => Code("MPX"),
        _ => Enum.IsDefined((PeDebugType)type) ? Inspect2Msg.PeDebugTypeNameText((PeDebugType)type) : Plain(type),
    };

    private static InspectionSection? LoadConfiguration(Image img, (uint Rva, uint Size) dir, ushort machine)
    {
        var d = img.Read(dir.Rva, 320);
        if (d.Length < 8) return null;
        int size = (int)Math.Min(U32(d, 0), (uint)d.Length);
        bool pe64 = img.Pe64;
        int W = pe64 ? 8 : 4;
        ulong Word(int at) => at + W <= size ? pe64 ? U64(d, at) : U32(d, at) : 0;
        bool Has(int at, int width) => at + width <= size;
        var fields = new List<InspectionField>
        {
            (InspectMsg.SizeText, Bytes(U32(d, 0))),
            (InspectMsg.TimeDateStampText, Stamp(U32(d, 4))),
        };
        // Field offsets differ between the 32-bit and 64-bit layouts.
        int cookie = pe64 ? 88 : 60, seTable = pe64 ? 96 : 64, seCount = pe64 ? 104 : 68, cfCheck = pe64 ? 112 : 72, cfTable = pe64 ? 128 : 80,
            cfCount = pe64 ? 136 : 84, guardFlags = pe64 ? 144 : 88, ehTable = pe64 ? 264 : 164, ehCount = pe64 ? 272 : 168, chpe = pe64 ? 200 : 124;
        if (Has(cookie, W)) fields.Add((Inspect2Msg.SecurityCookieText, Word(cookie) == 0 ? InspectMsg.NoneText : Hex(Word(cookie))));
        if (machine == 0x14C && Has(seCount, W) && Word(seTable) != 0)
            fields.Add(new(Inspect2Msg.SafeExceptionHandlersText, Inspect2Msg.HandlersText(Within(Word(seCount)))) { Key = InspectionSection.Keys.SafeExceptionHandlers });
        if (Has(cfCheck, W) && Word(cfCheck) != 0) fields.Add((Inspect2Msg.GuardCheckFunctionPointerText, Hex(Word(cfCheck))));
        if (Has(cfCount, W) && Word(cfTable) != 0) fields.Add((Inspect2Msg.GuardFunctionTableText, Inspect2Msg.FunctionsText(Within(Word(cfCount)))));
        if (Has(guardFlags, 4)) fields.Add((Inspect2Msg.GuardFlagsText, Flags<PeGuardFlag>(U32(d, guardFlags) & 0x0FFFFFFF, 8, Inspect2Msg.PeGuardFlagNameText)));
        if (Has(ehCount, W) && Word(ehTable) != 0) fields.Add((Inspect2Msg.EhContinuationTargetsText, Count(Word(ehCount))));
        if (Has(chpe, W) && Word(chpe) != 0) fields.Add((Inspect2Msg.HybridChpeMetadataText, Hex(Word(chpe))));
        return new InspectionSection(Inspect2Msg.LoadConfigurationText, fields);
    }

    private static InspectionSection? Tls(Image img, uint rva)
    {
        int w = img.Pe64 ? 8 : 4;
        var d = img.Read(rva, w * 4 + 8);
        if (d.Length < w * 4 + 8) return null;
        ulong Word(int i) => img.Pe64 ? U64(d, i * w) : U32(d, i * w);
        int callbacks = 0;
        if (Word(3) != 0 && img.Rva(Word(3)) is uint list)
        {
            var array = img.Read(list, 64 * w);
            while (callbacks < 64 && (callbacks + 1) * w <= array.Length && (img.Pe64 ? U64(array, callbacks * w) : U32(array, callbacks * w)) != 0) callbacks++;
        }
        return new InspectionSection(Inspect2Msg.ThreadLocalStorageTlsText, [
            (Inspect2Msg.RawDataText, Inspect2Msg.AddressRangeAndSizeText($"0x{Word(0):X}", $"0x{Word(1):X}", Within(Word(1) >= Word(0) ? Word(1) - Word(0) : 0))),
            (Inspect2Msg.IndexAddressText, Hex(Word(2))),
            (Inspect2Msg.CallbacksText, callbacks == 0 ? InspectMsg.NoneText
                : callbacks == 64 ? Inspect2Msg.CallbacksOrMoreBeforeEntryPointText(callbacks) : Inspect2Msg.CallbacksBeforeEntryPointText(callbacks)),
            (Inspect2Msg.SizeOfZeroFillText, Bytes(U32(d, w * 4))),
        ]);
    }

    private static InspectionSection RelocationsAndExceptions(Image img, (uint Rva, uint Size) relocations, (uint Rva, uint Size) exceptions, ushort machine, CancellationToken ct)
    {
        var fields = new List<InspectionField>();
        if (relocations.Rva != 0 && img.Offset(relocations.Rva) is var at and >= 0)
        {
            long blocks = 0, entries = 0, done = 0;
            while (done + 8 <= relocations.Size && blocks < 100_000)
            {
                if (blocks % 4096 == 0) ct.ThrowIfCancellationRequested();
                var head = img.R.Read(at + done, 8);
                if (head.Length < 8 || U32(head, 4) < 8) break;
                blocks++;
                entries += (U32(head, 4) - 8) / 2;
                done += U32(head, 4);
            }
            fields.Add((Inspect2Msg.BaseRelocationsText, Inspect2Msg.RelocationsInPagesText(entries, blocks)));
        }
        // Unwind information: a function table entry per function (12 bytes on x64, 8 on ARM64).
        int entry = machine switch { 0x8664 => 12, 0xAA64 or 0xA641 or 0xA64E => 8, _ => 0 };
        if (exceptions.Size != 0 && entry != 0) fields.Add((Inspect2Msg.FunctionsWithUnwindInformationText, Count(exceptions.Size / entry)));
        return new InspectionSection(Inspect2Msg.RelocationsAndUnwindingText, fields);
    }

    // ---- Names --------------------------------------------------------------------------------------------------------

    [FormatIdentifiers]
    private static string PeFormat(bool pe64) => pe64 ? "PE32+" : "PE32";

    private static LocalizedText Machine(ushort m) => m switch
    {
        0 => Inspect2Msg.AnyMachineText,
        0xEBC => Inspect2Msg.EfiByteCodeText,
        _ => Code(MachineName(m) ?? $"0x{m:X4}"),
    };

    /// <summary>The name of a kind of processor, or null for one that FileCat does not know.</summary>
    [FormatIdentifiers]
    private static string? MachineName(ushort m) => m switch
    {
        0x14C => "x86",
        0x8664 => "x64",
        0xAA64 => "ARM64",
        0xA641 => "ARM64EC",
        0xA64E => "ARM64X",
        0x1C0 => "ARM",
        0x1C2 => "ARM (Thumb)",
        0x1C4 => "ARM (Thumb-2)",
        0x200 => "Itanium",
        0x5032 => "RISC-V 32",
        0x5064 => "RISC-V 64",
        0x6232 => "LoongArch 32",
        0x6264 => "LoongArch 64",
        _ => null,
    };

    private static LocalizedText Subsystem(ushort s) => Enum.IsDefined((PeSubsystem)s) ? Inspect2Msg.PeSubsystemNameText((PeSubsystem)s) : Plain(s);

    /// <summary>"R-X code": what a program may do with a section, and what the section holds.</summary>
    private static LocalizedText SectionAccess(uint f)
    {
        foreach (var content in Enum.GetValues<PeSectionContent>())
            if ((f & (uint)content) != 0) return Inspect2Msg.AccessAndContentText(content, Access(f));
        return Code(Access(f));
    }

    [FormatIdentifiers]
    private static string Access(uint f) => ((f & 0x40000000) != 0 ? "R" : "-") + ((f & 0x80000000) != 0 ? "W" : "-") + ((f & 0x20000000) != 0 ? "X" : "-");

    private static LocalizedText SectionFlags(uint f)
    {
        var names = SectionFlagOrder.Where(flag => (f & (uint)flag) != 0).Select(Inspect2Msg.PeSectionFlagNameText).ToList();
        return names.Count > 0 ? Inspect2Msg.FlagsAndNamesText($"0x{f:X8}", Fmt.List(names, ListKind.Plain)) : Code($"0x{f:X8}");
    }

    private static readonly PeSectionFlag[] SectionFlagOrder = [PeSectionFlag.Discardable, PeSectionFlag.Shared, PeSectionFlag.NotCached, PeSectionFlag.NotPaged, PeSectionFlag.Comments];

    private static string Ascii(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        return Printable(Encoding.ASCII.GetString(end < 0 ? bytes : bytes[..end]));
    }

    internal static string Printable(string s) => new(s.Select(c => char.IsControl(c) ? '?' : c).ToArray());

    /// <summary>A byte, or 0 past the end: an optional header may be shorter than its fields (a damaged size, a cut file).</summary>
    private static byte U8(ReadOnlySpan<byte> b, int at) => at >= 0 && at < b.Length ? b[at] : (byte)0;

    private static ushort U16(ReadOnlySpan<byte> b, int at) => at >= 0 && at + 2 <= b.Length ? BinaryPrimitives.ReadUInt16LittleEndian(b[at..]) : (ushort)0;

    private static uint U32(ReadOnlySpan<byte> b, int at) => at >= 0 && at + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b[at..]) : 0;

    private static ulong U64(ReadOnlySpan<byte> b, int at) => at >= 0 && at + 8 <= b.Length ? BinaryPrimitives.ReadUInt64LittleEndian(b[at..]) : 0;
}
