using System.Buffers.Binary;
using System.Text;
using FileCat.Core.Localization;
using FileCat.Core.Messages;
using FileCat.Core.Resources;
using static FileCat.Core.Inspect.ReportValues;

namespace FileCat.Core.Inspect;

/// <summary>
/// Mach-O inspector (macOS and iOS executables and libraries, including universal "fat" files), as deep as otool: a
/// summary (type, PIE, libraries with their versions, build platform and tools, UUID, hardening), the code signature
/// (identifier, team, flags such as the hardened runtime, entitlements, and the certificates; read, not verified), the
/// Mach header, every load command, segments and sections, and the imported and exported symbols. Java class files share
/// the 0xCAFEBABE magic and are told apart. Static and bounded.
/// </summary>
public static class MachOInspector
{
    private const int MaxArchitectures = 16;
    private const int MaxLoadCommands = 512;
    private const int MaxSymbols = 200_000;
    private const int MaxListed = 5_000;
    private const int MaxSymbolNameChars = 4 * 1024 * 1024;

    private sealed class SymbolBudget
    {
        public int RemainingSymbols = MaxSymbols;
        public int RemainingNameChars = MaxSymbolNameChars;
    }

    public static InspectionReport? Inspect(IContentSource source, CancellationToken ct)
    {
        var r = new ContentReader(source);
        var symbols = new SymbolBudget();
        var head = r.Read(0, 32);
        if (head.Length < 8) return null;
        uint magicBe = BinaryPrimitives.ReadUInt32BigEndian(head);
        if (magicBe is 0xCAFEBABE or 0xCAFEBABF)
        {
            uint n = BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(4));
            // Java class files share the magic; their next field is a class-file version, far above any count of architectures.
            if (magicBe == 0xCAFEBABE && n >= 20) return JavaClass(head);
            return Fat(r, magicBe == 0xCAFEBABF, (int)n, symbols, ct);
        }
        return Thin(r, 0, symbols, ct, out var report) ? report : null;
    }

    private static InspectionReport JavaClass(byte[] head)
    {
        ushort minor = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4)), major = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(6));
        var java = JavaVersion(major) is { } version ? Code(version) : InspectMsg.UnknownText;
        return new InspectionReport(InspectMsg.JavaClassFileReportText(java),
            [new InspectionSection(InspectMsg.ClassFileText, [(InspectMsg.VersionText, InspectMsg.ValueWithMeaningText(Code($"{major}.{minor}"), java))])], []);
    }

    /// <summary>The Java that a class file needs, by its major version; null for a number from before Java.</summary>
    [FormatIdentifiers]
    private static string? JavaVersion(ushort major) => major switch
    {
        >= 53 => $"Java {major - 44}", 52 => "Java 8", 51 => "Java 7", 50 => "Java 6", 49 => "Java 5", >= 45 => "Java 1.x", _ => null,
    };

    private static InspectionReport Fat(ContentReader r, bool is64, int count, SymbolBudget symbols, CancellationToken ct)
    {
        var warnings = new List<LocalizedText>();
        if (count > MaxArchitectures) warnings.Add(InspectMsg.HeaderDeclaresArchitecturesText(count, MaxArchitectures));
        int entry = is64 ? 32 : 20;
        var table = r.Read(8, Math.Min(count, MaxArchitectures) * entry);
        var archs = new List<InspectionField>();
        var rows = new List<LocalizedText[]>();
        var sections = new List<InspectionSection>();
        for (int i = 0; i + entry <= table.Length; i += entry)
        {
            ct.ThrowIfCancellationRequested();
            int cpu = BinaryPrimitives.ReadInt32BigEndian(table.AsSpan(i)), subtype = BinaryPrimitives.ReadInt32BigEndian(table.AsSpan(i + 4));
            long offset = is64 ? (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(i + 8)), long.MaxValue) : BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i + 8));
            long size = is64 ? (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(table.AsSpan(i + 16)), long.MaxValue) : BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i + 12));
            uint align = BinaryPrimitives.ReadUInt32BigEndian(table.AsSpan(i + (is64 ? 24 : 16)));
            var architecture = Architecture(cpu, subtype);
            archs.Add((architecture, InspectMsg.SizeAtOffsetText(size, offset)));
            rows.Add([Cpu(cpu), Subtype(cpu, subtype), Hex((ulong)offset), Count(size), Alignment(align)]);
            // Every architecture in full, each section named for its architecture.
            if (Thin(r, offset, symbols, ct, out var slice) && slice is not null)
            {
                sections.AddRange(slice.Sections.Select(s => s with { Title = Fmt.LabelValue(architecture, s.Title) }));
                warnings.AddRange(slice.Warnings.Select(w => Fmt.LabelValue(architecture, w)));
            }
        }
        sections.Insert(0, new InspectionSection(InspectMsg.ArchitecturesText(archs.Count), archs)
            { Table = new InspectionTable([InspectMsg.CpuText, InspectMsg.SubtypeText, InspectMsg.OffsetText, InspectMsg.SizeText, InspectMsg.AlignText], rows) });
        return new InspectionReport(InspectMsg.MachOUniversalReportText(Fmt.List(archs.Select(a => a.Name), ListKind.Plain)), sections, warnings);
    }

    private readonly record struct Library(MachOLibraryLink Link, LocalizedText Path, uint Current, uint Compatibility);
    private readonly record struct Import(string Name, LocalizedText From);
    private readonly record struct Export(string Name, ulong Address);

    private static bool Thin(ContentReader r, long at, SymbolBudget symbols, CancellationToken ct, out InspectionReport? report)
    {
        report = null;
        var h = r.Read(at, 32);
        if (h.Length < 28) return false;
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(h);
        bool little, is64;
        switch (magic)
        {
            case 0xFEEDFACE: little = true; is64 = false; break;
            case 0xFEEDFACF: little = true; is64 = true; break;
            case 0xCEFAEDFE: little = false; is64 = false; break;
            case 0xCFFAEDFE: little = false; is64 = true; break;
            default: return false;
        }
        uint U32(ReadOnlySpan<byte> b, int o) => o < 0 || o + 4 > b.Length ? 0 : little ? BinaryPrimitives.ReadUInt32LittleEndian(b[o..]) : BinaryPrimitives.ReadUInt32BigEndian(b[o..]);
        ulong U64(ReadOnlySpan<byte> b, int o) => o < 0 || o + 8 > b.Length ? 0 : little ? BinaryPrimitives.ReadUInt64LittleEndian(b[o..]) : BinaryPrimitives.ReadUInt64BigEndian(b[o..]);
        ushort U16(ReadOnlySpan<byte> b, int o) => o < 0 || o + 2 > b.Length ? (ushort)0 : little ? BinaryPrimitives.ReadUInt16LittleEndian(b[o..]) : BinaryPrimitives.ReadUInt16BigEndian(b[o..]);
        int cpu = (int)U32(h, 4), subtype = (int)U32(h, 8);
        uint fileType = U32(h, 12), ncmds = U32(h, 16), sizeofcmds = U32(h, 20), flags = U32(h, 24);
        var warnings = new List<LocalizedText>();
        var type = Enum.IsDefined((MachOFileType)fileType) ? InspectMsg.MachOFileTypeNameText((MachOFileType)fileType) : InspectMsg.UnknownTypeText(fileType);
        var positionIndependent = (flags & 0x200000) != 0 ? InspectMsg.YesText : fileType == 2 ? InspectMsg.NoText : InspectMsg.NotApplicableText;
        var header = new List<InspectionField>
        {
            (InspectMsg.CpuText, Architecture(cpu, subtype)),
            (InspectMsg.TypeText, type),
            (InspectMsg.PositionIndependentPieText, positionIndependent),
        };
        if ((flags & 0x1000000) != 0) header.Add((InspectMsg.HeapText, InspectMsg.NotExecutableNoHeapExecutionText));
        if (ncmds > MaxLoadCommands) warnings.Add(InspectMsg.HeaderDeclaresLoadCommandsText(ncmds, MaxLoadCommands));
        var cmds = r.Read(at + (is64 ? 32 : 28), (int)Math.Min(sizeofcmds, 4 * 1024 * 1024));
        var libraries = new List<Library>();
        var runPaths = new List<LocalizedText>();
        var build = new List<InspectionField>();
        var commands = new List<LocalizedText[]>();
        var segments = new List<LocalizedText[]>();
        var sectionRows = new List<LocalizedText[]>();
        bool encrypted = false, restricted = false;
        (uint Offset, uint Size)? signature = null;
        (uint SymOff, uint NSyms, uint StrOff, uint StrSize)? symtab = null;
        LocalizedText Str(ReadOnlySpan<byte> command, int offsetField)
        {
            uint o = U32(command, offsetField);
            return o < command.Length ? Outside(Cstr(command[(int)o..])) : InspectMsg.UnreadableText;
        }
        string Name16(ReadOnlySpan<byte> b, int o) => o + 16 <= b.Length ? Cstr(b.Slice(o, 16)) : "";
        int pos = 0;
        for (int i = 0; i < Math.Min(ncmds, MaxLoadCommands) && pos + 8 <= cmds.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            uint cmd = U32(cmds, pos), size = U32(cmds, pos + 4);
            if (size < 8 || pos + size > cmds.Length)
            {
                warnings.Add(InspectMsg.LoadCommandDamagedRestNotReadText);
                break;
            }
            var c = cmds.AsSpan(pos, (int)size);
            var detail = LocalizedText.Empty;
            switch (cmd & 0x7FFFFFFF)
            {
                case 0x1 or 0x19: // LC_SEGMENT, LC_SEGMENT_64
                {
                    bool wide = (cmd & 0x7FFFFFFF) == 0x19;
                    string name = Name16(c, 8);
                    ulong vmaddr = wide ? U64(c, 24) : U32(c, 24), vmsize = wide ? U64(c, 32) : U32(c, 28);
                    ulong fileoff = wide ? U64(c, 40) : U32(c, 32), filesize = wide ? U64(c, 48) : U32(c, 36);
                    uint maxprot = U32(c, wide ? 56 : 40), initprot = U32(c, wide ? 60 : 44), nsects = U32(c, wide ? 64 : 48), segFlags = U32(c, wide ? 68 : 52);
                    segments.Add([Outside(name), Hex(vmaddr), Count(vmsize), Hex(fileoff), Count(filesize), Code($"{Protection(initprot)}/{Protection(maxprot)}"), Plain(nsects), SegmentFlags(segFlags)]);
                    if (name == "__RESTRICT") restricted = true;
                    int sectionSize = wide ? 80 : 68, first = wide ? 72 : 56;
                    for (int s = 0; s < Math.Min(nsects, 256) && first + (s + 1) * sectionSize <= c.Length; s++)
                    {
                        var sec = c.Slice(first + s * sectionSize, sectionSize);
                        ulong addr = wide ? U64(sec, 32) : U32(sec, 32), secSize = wide ? U64(sec, 40) : U32(sec, 36);
                        uint offset = U32(sec, wide ? 48 : 40), align = U32(sec, wide ? 52 : 44), secFlags = U32(sec, wide ? 64 : 56);
                        sectionRows.Add([Outside(Name16(sec, 16)), Outside(Name16(sec, 0)), Hex(addr), Count(secSize), Hex(offset), Alignment(align), SectionType(secFlags & 0xFF), SectionAttributes(secFlags)]);
                    }
                    detail = InspectMsg.SegmentWithSectionsText(name, nsects);
                    break;
                }
                case 0x2 when c.Length >= 24: // LC_SYMTAB
                    symtab = (U32(c, 8), U32(c, 12), U32(c, 16), U32(c, 20));
                    detail = InspectMsg.SymbolCountText(U32(c, 12));
                    break;
                case 0xB when c.Length >= 80: // LC_DYSYMTAB
                    detail = Fmt.List([InspectMsg.LocalSymbolsText(U32(c, 12)), InspectMsg.DefinedExternalSymbolsText(U32(c, 20)), InspectMsg.UndefinedSymbolsText(U32(c, 28))], ListKind.Plain);
                    break;
                case 0xC or 0x18 or 0x1F or 0x20 or 0x23 when c.Length >= 24: // LC_LOAD_DYLIB, LC_LOAD_WEAK_DYLIB, LC_REEXPORT_DYLIB, LC_LAZY_LOAD_DYLIB, LC_LOAD_UPWARD_DYLIB
                {
                    var link = (MachOLibraryLink)(cmd & 0x7FFFFFFF);
                    libraries.Add(new Library(Enum.IsDefined(link) ? link : MachOLibraryLink.Load, Str(c, 8), U32(c, 16), U32(c, 20)));
                    detail = Str(c, 8);
                    break;
                }
                case 0xD when c.Length >= 24: // LC_ID_DYLIB
                    header.Add((InspectMsg.LibraryNameText, Str(c, 8)));
                    header.Add((InspectMsg.LibraryVersionText, InspectMsg.VersionCompatibleWithText(Version3(U32(c, 16)), Version3(U32(c, 20)))));
                    detail = Str(c, 8);
                    break;
                case 0xE when c.Length >= 12: // LC_LOAD_DYLINKER
                    header.Add((InspectMsg.DynamicLinkerText, Str(c, 8)));
                    detail = Str(c, 8);
                    break;
                case 0x1C when c.Length >= 12: // LC_RPATH
                    runPaths.Add(Str(c, 8));
                    detail = Str(c, 8);
                    break;
                case 0x1B when c.Length >= 24: // LC_UUID
                    header.Add((Code("UUID"), Code(new Guid(c.Slice(8, 16), bigEndian: true).ToString().ToUpperInvariant())));
                    break;
                case 0x1D when c.Length >= 16: // LC_CODE_SIGNATURE
                    signature = (U32(c, 8), U32(c, 12));
                    detail = InspectMsg.SizeAtAddressText(U32(c, 12), $"0x{U32(c, 8):X}");
                    break;
                case 0x21 or 0x2C when c.Length >= 20: // LC_ENCRYPTION_INFO(_64): cryptid
                    encrypted |= U32(c, 16) != 0;
                    detail = U32(c, 16) != 0 ? InspectMsg.EncryptedText : InspectMsg.NotEncryptedText;
                    break;
                case 0x28 when c.Length >= 24: // LC_MAIN
                    header.Add((InspectMsg.EntryPointOffsetText, Hex(U64(c, 8))));
                    if (U64(c, 16) != 0) header.Add((InspectMsg.StackSizeText, Bytes(U64(c, 16))));
                    detail = InspectMsg.EntryAtText($"0x{U64(c, 8):X}");
                    break;
                case 0x32 when c.Length >= 24: // LC_BUILD_VERSION
                {
                    build.Add((InspectMsg.PlatformText, Platform(U32(c, 8))));
                    build.Add((InspectMsg.MinimumOsText, Code(Version3(U32(c, 12)))));
                    build.Add((Code("SDK"), Code(Version3(U32(c, 16)))));
                    uint tools = U32(c, 20);
                    for (int t = 0; t < Math.Min(tools, 16) && 24 + t * 8 + 8 <= c.Length; t++)
                        build.Add((InspectMsg.BuiltWithText, InspectMsg.ProductAndVersionText(Tool(U32(c, 24 + t * 8)), Version3(U32(c, 28 + t * 8)))));
                    detail = InspectMsg.ProductAndVersionText(Platform(U32(c, 8)), Version3(U32(c, 12)));
                    break;
                }
                case 0x24 or 0x25 or 0x2F or 0x30 when c.Length >= 16: // LC_VERSION_MIN_*
                    build.Add((InspectMsg.PlatformText, Code((cmd & 0x7FFFFFFF) switch { 0x24 => "macOS", 0x25 => "iOS", 0x2F => "tvOS", _ => "watchOS" })));
                    build.Add((InspectMsg.MinimumOsText, Code(Version3(U32(c, 8)))));
                    build.Add((Code("SDK"), Code(Version3(U32(c, 12)))));
                    detail = Code(Version3(U32(c, 8)));
                    break;
                case 0x2A when c.Length >= 16: // LC_SOURCE_VERSION: A.B.C.D.E in 24.10.10.10.10 bits
                {
                    ulong v = U64(c, 8);
                    string version = $"{v >> 40}.{(v >> 30) & 0x3FF}.{(v >> 20) & 0x3FF}.{(v >> 10) & 0x3FF}.{v & 0x3FF}";
                    if (v != 0) build.Add((InspectMsg.SourceVersionText, Code(version)));
                    detail = Code(version);
                    break;
                }
                case 0x2D when c.Length >= 12: // LC_LINKER_OPTION
                {
                    var options = Encoding.UTF8.GetString(c[12..]).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    detail = Outside(Printable(string.Join(" ", options.Take(16))));
                    break;
                }
                case 0x22 or 0x26 or 0x29 or 0x1E or 0x33 or 0x34 or 0x2B or 0x2E when c.Length >= 16: // linkedit data
                    detail = InspectMsg.SizeAtAddressText(U32(c, 12), $"0x{U32(c, 8):X}");
                    break;
            }
            commands.Add([Plain(i), Code(CommandName(cmd)), Count(size), detail]);
            pos += (int)size;
        }

        // Symbols: undefined external ones are imports (with the library that provides them), defined external ones exports.
        var imports = new List<Import>();
        var exports = new List<Export>();
        int localSymbols = 0;
        if (symtab is { } st && st.NSyms > 0)
        {
            int entry = is64 ? 16 : 12;
            int count = (int)Math.Min(st.NSyms, (uint)symbols.RemainingSymbols);
            symbols.RemainingSymbols -= count;
            var table = r.Read(at + st.SymOff, count * entry);
            var names = r.Read(at + st.StrOff, (int)Math.Min(st.StrSize, 16u << 20));
            var decodedNames = new Dictionary<uint, string>();
            for (int i = 0; (i + 1) * entry <= table.Length; i++)
            {
                if (i % 4096 == 0) ct.ThrowIfCancellationRequested();
                var s = table.AsSpan(i * entry, entry);
                uint strx = U32(s, 0);
                byte nType = s[4];
                if ((nType & 0xE0) != 0 || strx >= names.Length) continue; // debug entries
                if ((nType & 0x01) == 0)
                {
                    if ((nType & 0x0E) == 0x0E) localSymbols++;
                    continue;
                }
                if (!decodedNames.TryGetValue(strx, out string? name))
                {
                    name = Cstr(names.AsSpan((int)strx, Math.Min(names.Length - (int)strx, 512)));
                    if (name.Length > symbols.RemainingNameChars)
                    {
                        warnings.Add(InspectMsg.SymbolNamesExceedBudgetText(MaxSymbolNameChars));
                        break;
                    }
                    symbols.RemainingNameChars -= name.Length;
                    decodedNames.Add(strx, name);
                }
                int kind = nType & 0x0E;
                if (kind == 0)
                {
                    int ordinal = (U16(s, 6) >> 8) & 0xFF;
                    imports.Add(new(name, ordinal switch
                    {
                        0 => InspectMsg.ThisImageText,
                        0xFE => InspectMsg.LookedUpAtRunTimeText,
                        0xFF => InspectMsg.MainExecutableText,
                        _ when ordinal <= libraries.Count => libraries[ordinal - 1].Path,
                        _ => InspectMsg.LibraryAtPositionText(ordinal),
                    }));
                }
                else if (kind == 0x0E && (nType & 0x10) == 0) exports.Add(new(name, is64 ? U64(s, 8) : U32(s, 8)));
            }
            if (st.NSyms > count) warnings.Add(InspectMsg.SymbolTableLargerText(st.NSyms, count, MaxSymbols));
            var counts = Fmt.List([InspectMsg.ExportedSymbolCountText(exports.Count), InspectMsg.ImportedSymbolCountText(imports.Count), InspectMsg.LocalSymbolsText(localSymbols)], ListKind.Plain);
            header.Add((InspectMsg.SymbolsText, localSymbols == 0 ? InspectMsg.ValueWithMeaningText(counts, InspectMsg.StrippedText) : counts));
        }

        // The code signature: a big-endian SuperBlob of the code directory, requirements, entitlements, and CMS signature.
        var signatureFields = new List<InspectionField>
        {
            (InspectMsg.StatusText, signature is not null ? InspectMsg.SignaturePresentNotVerifiedText : InspectMsg.NoCodeSignatureText),
            (InspectMsg.EncryptedLabelText, encrypted ? InspectMsg.YesAppStoreEncryptionText : InspectMsg.NoText),
        };
        var signatureChildren = new List<InspectionSection>();
        bool hardened = false;
        if (signature is { } sig && sig.Size >= 12) CodeSignature(r.Read(at + sig.Offset, (int)Math.Min(sig.Size, 4u << 20)), signatureFields, signatureChildren, ref hardened);

        var sections = new List<InspectionSection> { new(InspectMsg.HeaderText, header) };
        if (build.Count > 0) sections.Add(new InspectionSection(InspectMsg.BuildText, build));
        if (libraries.Count > 0 || runPaths.Count > 0)
            sections.Add(new InspectionSection(InspectMsg.LibrariesText(libraries.Count(l => l.Link != MachOLibraryLink.ReExport)), [.. runPaths.Select(p => (InspectMsg.RunPathText, p))])
            {
                // The path last: framework paths are long, and the columns before it stay aligned.
                Table = new InspectionTable([InspectMsg.HowText, InspectMsg.CurrentVersionOfLibraryText, InspectMsg.CompatibilityText, InspectMsg.LibraryText],
                    [.. libraries.Select(l => new[] { InspectMsg.LibraryLinkNameText(l.Link), Code(Version3(l.Current)), Code(Version3(l.Compatibility)), l.Path })]),
            });
        var security = new List<InspectionField>
        {
            (InspectMsg.PositionIndependentPieText, positionIndependent),
            (InspectMsg.NonExecutableHeapText, (flags & 0x1000000) != 0 ? InspectMsg.YesText : InspectMsg.NotRequestedText),
            (InspectMsg.ExecutableStackText, (flags & 0x20000) != 0 ? InspectMsg.AllowedStackExecutionText : InspectMsg.NoText),
            (InspectMsg.HardenedRuntimeText, signature is null ? InspectMsg.NoNotSignedText : hardened ? InspectMsg.YesText : InspectMsg.NoText),
        };
        if (imports.Count > 0)
            security.Add((InspectMsg.StackProtectorText, imports.Any(i => i.Name is "___stack_chk_fail" or "___stack_chk_guard") ? InspectMsg.YesSymbolUsedText("___stack_chk_fail") : InspectMsg.NoSignOfItText));
        if (SubtypeName(cpu, subtype) is "arm64e" or "arm64e.x1")
            security.Add((InspectMsg.PointerAuthenticationText, InspectMsg.ValueWithMeaningText(InspectMsg.YesText, Subtype(cpu, subtype))));
        if (restricted) security.Add((InspectMsg.RestrictedSegmentText, InspectMsg.YesDyldIgnoresEnvironmentText));
        sections.Add(new InspectionSection(InspectMsg.SecurityFeaturesText, security));
        sections.Add(new InspectionSection(InspectMsg.SignatureText, signatureFields) { Children = signatureChildren });
        sections.Add(new InspectionSection(InspectMsg.MachHeaderText, [
            (InspectMsg.MagicText, InspectMsg.ValueWithMeaningText(Code($"0x{magic:X8}"),
                Fmt.List([InspectMsg.BitWidthText(is64 ? 64 : 32), little ? InspectMsg.LittleEndianText : InspectMsg.BigEndianText], ListKind.Plain))),
            (InspectMsg.CpuTypeText, InspectMsg.ValueWithMeaningText(Code($"0x{cpu:X8}"), Cpu(cpu))),
            (InspectMsg.CpuSubtypeText, InspectMsg.ValueWithMeaningText(Code($"0x{subtype:X8}"), Subtype(cpu, subtype))),
            (InspectMsg.FileTypeText, InspectMsg.ValueWithMeaningText(Plain(fileType), type)),
            (InspectMsg.LoadCommandsText, InspectMsg.CountAndSizeText(ncmds, sizeofcmds)),
            (InspectMsg.FlagsText, HeaderFlags(flags)),
        ]));
        sections.Add(new InspectionSection(InspectMsg.LoadCommandsTableText(commands.Count), [])
            { Table = new InspectionTable([Code("#"), InspectMsg.CommandText, InspectMsg.SizeText, InspectMsg.DetailText], commands) });
        if (segments.Count > 0)
            sections.Add(new InspectionSection(InspectMsg.SegmentsText(segments.Count), [])
            {
                Table = new InspectionTable([InspectMsg.NameText, InspectMsg.VmAddressText, InspectMsg.VmSizeText, InspectMsg.FileOffsetText, InspectMsg.FileSizeText, InspectMsg.AccessNowMostText,
                    InspectMsg.SectionsText, InspectMsg.FlagsText], segments),
            });
        if (sectionRows.Count > 0)
            sections.Add(new InspectionSection(InspectMsg.SectionsTableText(sectionRows.Count), [])
            {
                Table = new InspectionTable([InspectMsg.SegmentText, InspectMsg.SectionText, InspectMsg.AddressText, InspectMsg.SizeText, InspectMsg.OffsetText, InspectMsg.AlignText, InspectMsg.TypeText,
                    InspectMsg.AttributesText], sectionRows),
            });
        if (imports.Count > 0)
            sections.Add(new InspectionSection(InspectMsg.ImportedSymbolsText(imports.Count), [])
            {
                Table = new InspectionTable([InspectMsg.SymbolText, InspectMsg.FromText], [.. imports.Take(MaxListed).Select(i => new[] { Outside(i.Name), i.From })])
                    { More = imports.Count > MaxListed ? InspectMsg.MoreNotListedText(imports.Count - MaxListed) : null },
            });
        if (exports.Count > 0)
            sections.Add(new InspectionSection(InspectMsg.ExportedSymbolsText(exports.Count), [])
            {
                Table = new InspectionTable([InspectMsg.SymbolText, InspectMsg.AddressText], [.. exports.Take(MaxListed).Select(e => new[] { Outside(e.Name), Hex(e.Address) })])
                    { More = exports.Count > MaxListed ? InspectMsg.MoreNotListedText(exports.Count - MaxListed) : null },
            });
        report = new InspectionReport(InspectMsg.MachOReportText(is64 ? 64 : 32, Architecture(cpu, subtype)), sections, warnings);
        return true;
    }

    /// <summary>What an address must be a multiple of: an exponent in a sound file.</summary>
    private static LocalizedText Alignment(uint align) => align < 32 ? Code($"2^{align}") : Plain(align);

    /// <summary>The code directory's identifier, team, flags, and hashes; entitlements; the CMS signature's certificates.</summary>
    private static void CodeSignature(byte[] d, List<InspectionField> fields, List<InspectionSection> children, ref bool hardened)
    {
        static uint Be(ReadOnlySpan<byte> b, int o) => o >= 0 && o + 4 <= b.Length ? BinaryPrimitives.ReadUInt32BigEndian(b[o..]) : 0;
        if (Be(d, 0) != 0xFADE0CC0) return;
        uint count = Be(d, 8);
        bool certificate = false;
        for (int i = 0; i < Math.Min(count, 32); i++)
        {
            uint slot = Be(d, 12 + i * 8), offset = Be(d, 16 + i * 8);
            if (offset >= d.Length || d.Length - offset < 8) continue;
            var blob = d.AsSpan((int)offset);
            uint magic = Be(blob, 0), length = Math.Min(Be(blob, 4), (uint)blob.Length);
            if (magic == 0xFADE0C02 && slot == 0 && length >= 44)
            {
                // The code directory.
                uint version = Be(blob, 8), flags = Be(blob, 12), identOffset = Be(blob, 20), nCodeSlots = Be(blob, 28);
                byte hashType = blob[37], pageShift = blob[39];
                if (identOffset < length) fields.Add((InspectMsg.IdentifierText, Outside(Cstr(blob[(int)identOffset..(int)length]))));
                if (version >= 0x20200 && length >= 52 && Be(blob, 48) is var team and > 0 && team < length) fields.Add((InspectMsg.TeamIdText, Outside(Cstr(blob[(int)team..(int)length]))));
                hardened = (flags & 0x10000) != 0;
                fields.Add((InspectMsg.CodeSigningFlagsText, SigningFlags(flags)));
                fields.Add((InspectMsg.HashesText, InspectMsg.PagesOfSizeText(nCodeSlots, pageShift is > 0 and < 32 ? 1u << pageShift : 0, hashType switch
                {
                    1 => Code("SHA-1"),
                    2 => Code("SHA-256"),
                    3 => InspectMsg.ValueWithMeaningText(Code("SHA-256"), InspectMsg.TruncatedText),
                    4 => Code("SHA-384"),
                    _ => InspectMsg.UnknownTypeText(hashType),
                })));
                fields.Add((InspectMsg.CodeDirectoryVersionText, Hex(version)));
                if ((flags & 0x2) != 0) fields.Add(new(InspectMsg.SignedText, InspectMsg.AdHocNoCertificateNoIdentityText) { Key = InspectionSection.Keys.Signed });
            }
            else if (magic == 0xFADE7171 && length > 8)
            {
                // Entitlements: an XML property list.
                var text = Encoding.UTF8.GetString(blob[8..(int)length]);
                children.Add(new InspectionSection(InspectMsg.EntitlementsText, []) { Lines = [.. text.Split('\n').Take(500).Select(l => Outside(Printable(l.TrimEnd('\r'))))] });
            }
            else if (magic == 0xFADE0B01 && length > 8)
            {
                certificate = true;
                if (SignedData.Read(blob[8..(int)length].ToArray()) is { } cms)
                {
                    if (cms.Signer is not null) fields.Add((InspectMsg.SignedByText, Outside(cms.Signer)));
                    if (cms.Certificates.Count > 0) children.Add(SignedData.Section(cms.Certificates));
                }
            }
        }
        if (!certificate && fields.All(f => f.Key != InspectionSection.Keys.Signed))
            fields.Add(new(InspectMsg.SignedText, InspectMsg.WithoutCertificateText) { Key = InspectionSection.Keys.Signed });
    }

    private static LocalizedText SigningFlags(uint f)
    {
        var names = Enum.GetValues<MachOSigningFlag>().Where(flag => (f & (uint)flag) != 0)
            .Select(flag => flag == MachOSigningFlag.GetTaskAllow ? Code("get-task-allow") : InspectMsg.SigningFlagNameText(flag)).ToList();
        var bits = Code($"0x{f:X8}");
        return names.Count > 0 ? InspectMsg.ValueWithMeaningText(bits, Fmt.List(names, ListKind.Plain)) : bits;
    }

    private static LocalizedText HeaderFlags(uint f)
    {
        var names = HeaderFlagNames.Where(n => (f & n.Bit) != 0).Select(n => n.Name).ToList();
        var bits = Code($"0x{f:X8}");
        return names.Count > 0 ? InspectMsg.ValueWithMeaningText(bits, Code(string.Join(" ", names))) : bits;
    }

    [FormatIdentifiers]
    private static readonly (uint Bit, string Name)[] HeaderFlagNames =
    [
        (0x1, "NOUNDEFS"), (0x2, "INCRLINK"), (0x4, "DYLDLINK"), (0x8, "BINDATLOAD"), (0x10, "PREBOUND"),
        (0x20, "SPLIT_SEGS"), (0x80, "TWOLEVEL"), (0x100, "FORCE_FLAT"), (0x200, "NOMULTIDEFS"), (0x2000, "SUBSECTIONS_VIA_SYMBOLS"),
        (0x8000, "WEAK_DEFINES"), (0x10000, "BINDS_TO_WEAK"), (0x20000, "ALLOW_STACK_EXECUTION"), (0x40000, "ROOT_SAFE"), (0x80000, "SETUID_SAFE"),
        (0x100000, "NO_REEXPORTED_DYLIBS"), (0x200000, "PIE"), (0x400000, "DEAD_STRIPPABLE_DYLIB"), (0x800000, "HAS_TLV_DESCRIPTORS"),
        (0x1000000, "NO_HEAP_EXECUTION"), (0x2000000, "APP_EXTENSION_SAFE"), (0x8000000, "SIM_SUPPORT"), (0x80000000, "DYLIB_IN_CACHE"),
    ];

    [FormatIdentifiers]
    private static string CommandName(uint cmd) => (cmd & 0x7FFFFFFF) switch
    {
        0x1 => "LC_SEGMENT", 0x2 => "LC_SYMTAB", 0x3 => "LC_SYMSEG", 0x4 => "LC_THREAD", 0x5 => "LC_UNIXTHREAD", 0xB => "LC_DYSYMTAB",
        0xC => "LC_LOAD_DYLIB", 0xD => "LC_ID_DYLIB", 0xE => "LC_LOAD_DYLINKER", 0xF => "LC_ID_DYLINKER", 0x10 => "LC_PREBOUND_DYLIB",
        0x11 => "LC_ROUTINES", 0x12 => "LC_SUB_FRAMEWORK", 0x13 => "LC_SUB_UMBRELLA", 0x14 => "LC_SUB_CLIENT", 0x15 => "LC_SUB_LIBRARY",
        0x16 => "LC_TWOLEVEL_HINTS", 0x17 => "LC_PREBIND_CKSUM", 0x18 => "LC_LOAD_WEAK_DYLIB", 0x19 => "LC_SEGMENT_64", 0x1A => "LC_ROUTINES_64",
        0x1B => "LC_UUID", 0x1C => "LC_RPATH", 0x1D => "LC_CODE_SIGNATURE", 0x1E => "LC_SEGMENT_SPLIT_INFO", 0x1F => "LC_REEXPORT_DYLIB",
        0x20 => "LC_LAZY_LOAD_DYLIB", 0x21 => "LC_ENCRYPTION_INFO", 0x22 => (cmd & 0x80000000) != 0 ? "LC_DYLD_INFO_ONLY" : "LC_DYLD_INFO",
        0x23 => "LC_LOAD_UPWARD_DYLIB", 0x24 => "LC_VERSION_MIN_MACOSX", 0x25 => "LC_VERSION_MIN_IPHONEOS", 0x26 => "LC_FUNCTION_STARTS",
        0x27 => "LC_DYLD_ENVIRONMENT", 0x28 => "LC_MAIN", 0x29 => "LC_DATA_IN_CODE", 0x2A => "LC_SOURCE_VERSION", 0x2B => "LC_DYLIB_CODE_SIGN_DRS",
        0x2C => "LC_ENCRYPTION_INFO_64", 0x2D => "LC_LINKER_OPTION", 0x2E => "LC_LINKER_OPTIMIZATION_HINT", 0x2F => "LC_VERSION_MIN_TVOS",
        0x30 => "LC_VERSION_MIN_WATCHOS", 0x31 => "LC_NOTE", 0x32 => "LC_BUILD_VERSION", 0x33 => "LC_DYLD_EXPORTS_TRIE", 0x34 => "LC_DYLD_CHAINED_FIXUPS",
        0x35 => "LC_FILESET_ENTRY", 0x36 => "LC_ATOM_INFO",
        _ => $"0x{cmd:X}",
    };

    private static string Protection(uint p) => ((p & 1) != 0 ? "r" : "-") + ((p & 2) != 0 ? "w" : "-") + ((p & 4) != 0 ? "x" : "-");

    private static LocalizedText SegmentFlags(uint f) =>
        Fmt.List(Enum.GetValues<MachOSegmentFlag>().Where(flag => (f & (uint)flag) != 0).Select(InspectMsg.SegmentFlagNameText), ListKind.Plain);

    private static LocalizedText SectionType(uint type) => (MachOSectionType)type switch
    {
        MachOSectionType.DTrace => Code("DTrace"),
        var known when Enum.IsDefined(known) => InspectMsg.SectionTypeNameText(known),
        _ => InspectMsg.UnknownTypeText(type),
    };

    private static LocalizedText SectionAttributes(uint f) =>
        Fmt.List(SectionAttributeOrder.Where(a => (f & (uint)a) != 0).Select(InspectMsg.SectionAttributeNameText), ListKind.Plain);

    /// <summary>What a section holds comes before what the linker does with it.</summary>
    private static readonly MachOSectionAttribute[] SectionAttributeOrder =
        [MachOSectionAttribute.InstructionsOnly, MachOSectionAttribute.SomeInstructions, MachOSectionAttribute.Debug, MachOSectionAttribute.SelfModifying, MachOSectionAttribute.NoDeadStrip];

    private static string Cstr(ReadOnlySpan<byte> b)
    {
        b = b[..Math.Min(b.Length, 512)];
        int end = b.IndexOf((byte)0);
        var s = Encoding.UTF8.GetString(end < 0 ? b : b[..end]);
        return Printable(s);
    }

    private static string Printable(string s) => new(s.Select(ch => char.IsControl(ch) ? '?' : ch).ToArray());

    /// <summary>xxxx.yy.zz, as Mach-O packs versions (a trailing .0 left out).</summary>
    private static string Version3(uint v) => $"{v >> 16}.{(v >> 8) & 0xFF}" + ((v & 0xFF) != 0 ? $".{v & 0xFF}" : "");

    private static LocalizedText Platform(uint p) => PlatformName(p) is { } name ? Code(name) : InspectMsg.UnknownPlatformText(p);

    [FormatIdentifiers]
    private static string? PlatformName(uint p) => p switch
    {
        1 => "macOS", 2 => "iOS", 3 => "tvOS", 4 => "watchOS", 5 => "bridgeOS", 6 => "Mac Catalyst", 7 => "iOS Simulator",
        8 => "tvOS Simulator", 9 => "watchOS Simulator", 10 => "DriverKit", 11 => "visionOS", 12 => "visionOS Simulator",
        _ => null,
    };

    private static LocalizedText Tool(uint tool) => ToolName(tool) is { } name ? Code(name) : InspectMsg.UnknownToolText(tool);

    [FormatIdentifiers]
    private static string? ToolName(uint tool) => tool switch { 1 => "clang", 2 => "swift", 3 => "ld", 4 => "lld", 1024 => "Metal", 1025 => "AIR linker", _ => null };

    private static LocalizedText Cpu(int cpu) => CpuName(cpu) is { } name ? Code(name) : InspectMsg.UnknownCpuText(cpu);

    [FormatIdentifiers]
    private static string? CpuName(int cpu) => (cpu & 0xFFFFFF) switch
    {
        7 => (cpu & 0x01000000) != 0 ? "x86-64" : "x86",
        12 => (cpu & 0x01000000) != 0 ? "ARM64" : (cpu & 0x02000000) != 0 ? "ARM64_32" : "ARM",
        18 => (cpu & 0x01000000) != 0 ? "PowerPC 64" : "PowerPC",
        _ => null,
    };

    private static LocalizedText Architecture(int cpu, int subtype) =>
        SubtypeName(cpu, subtype) is null ? Cpu(cpu) : InspectMsg.ValueWithMeaningText(Cpu(cpu), Subtype(cpu, subtype));

    private static LocalizedText Subtype(int cpu, int subtype) => SubtypeName(cpu, subtype) is { } name ? Code(name) : InspectMsg.AllProcessorsText;

    /// <summary>Which processors of its kind a program is for; null: all of them.</summary>
    [FormatIdentifiers]
    private static string? SubtypeName(int cpu, int subtype) => ((cpu & 0xFFFFFF), subtype & 0xFFFFFF) switch
    {
        (12, 2) when (cpu & 0x01000000) != 0 => "arm64e",
        (12, 12) when (cpu & 0x01000000) != 0 => "arm64e.x1",
        (12, 1) when (cpu & 0x01000000) != 0 => "arm64 v8",
        (12, 0) => null,
        (12, 9) => "armv7",
        (12, 11) => "armv7s",
        (12, 12) => "armv7k",
        (7, 3) => null,
        (7, 8) => "Haswell",
        (_, 0) => null,
        (_, var s) => $"{s}",
    };
}
