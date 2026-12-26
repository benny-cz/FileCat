namespace FileCat.Core.Inspect;

// The numbers are the format's own (winnt.h, verrsrc.h), except where a comment says otherwise.

/// <summary>A tool that a Rich header names (FileCat's own numbers).</summary>
internal enum RichTool
{
    OlderImports, Resources, IlAssembler, PhoenixCompiler, Linker, ResourceConverter, OmfConverter, ProfileConverter, Assembler, ImportLibrary, Exports,
    AliasObject,
}

/// <summary>How a compiler made an object, or which edition it was (FileCat's own numbers).</summary>
internal enum CompilerMode { Plain, WholeProgram, ProfileInstrumented, ProfileOptimized, Cil, StandardEdition, LearningEdition }

/// <summary>The tables that an optional header lists, by their places in the list.</summary>
internal enum PeDirectory
{
    ExportTable, ImportTable, ResourceTable, ExceptionTable, CertificateTable, BaseRelocationTable, Debug, Architecture, GlobalPointer, ThreadLocalStorage,
    LoadConfiguration, BoundImport, ImportAddressTable, DelayLoadImport, DotNetRuntimeHeader, Reserved,
}

/// <summary>What a section holds, by its characteristics.</summary>
internal enum PeSectionContent { Code = 0x20, Data = 0x40, Zeros = 0x80 }

/// <summary>A property of a section.</summary>
internal enum PeSectionFlag { Comments = 0x200, Discardable = 0x02000000, NotCached = 0x04000000, NotPaged = 0x08000000, Shared = 0x10000000 }

/// <summary>A flag of the file header.</summary>
internal enum PeFileFlag
{
    RelocationsStripped = 0x1, ExecutableImage = 0x2, LineNumbersStripped = 0x4, LocalSymbolsStripped = 0x8, AggressiveWorkingSetTrim = 0x10,
    LargeAddressAware = 0x20, BytesReversedLow = 0x80, Machine32Bit = 0x100, DebugInformationStripped = 0x200, RunFromSwapWhenRemovable = 0x400,
    RunFromSwapWhenOnNetwork = 0x800, SystemFile = 0x1000, Dll = 0x2000, UniprocessorOnly = 0x4000, BytesReversedHigh = 0x8000,
}

/// <summary>A flag of the optional header's DLL characteristics.</summary>
internal enum PeDllFlag
{
    HighEntropyAslr = 0x20, DynamicBase = 0x40, ForceIntegrity = 0x80, NxCompatible = 0x100, NoIsolation = 0x200, NoSeh = 0x400, NoBind = 0x800,
    AppContainer = 0x1000, WdmDriver = 0x2000, ControlFlowGuard = 0x4000, TerminalServerAware = 0x8000,
}

/// <summary>A flag of the extended DLL characteristics.</summary>
internal enum PeExtendedDllFlag
{
    CetCompatible = 0x1, CetStrict = 0x2, CetRelaxedValidation = 0x4, CetDynamicApisInProcess = 0x8, ForwardCfiCompatible = 0x40, HotPatchCompatible = 0x80,
}

/// <summary>A flag of the load configuration's guard flags.</summary>
internal enum PeGuardFlag
{
    CfInstrumented = 0x100, CfWriteInstrumented = 0x200, CfFunctionTable = 0x400, SecurityCookieUnused = 0x800, ProtectedDelayLoadIat = 0x1000,
    DelayLoadIatInOwnSection = 0x2000, ExportSuppressionInfo = 0x4000, ExportSuppression = 0x8000, LongJumpTable = 0x10000,
    ReturnFlowInstrumented = 0x20000, ReturnFlow = 0x40000, ReturnFlowStrict = 0x80000, Retpoline = 0x100000, EhContinuationTable = 0x400000,
    Xfg = 0x800000, CastGuard = 0x1000000, MemcpyGuard = 0x2000000,
}

/// <summary>What runs a program.</summary>
internal enum PeSubsystem
{
    Native = 1, WindowsGui = 2, WindowsConsole = 3, Os2Console = 5, PosixConsole = 7, WindowsCe = 9, EfiApplication = 10, EfiBootDriver = 11,
    EfiRuntimeDriver = 12, EfiRom = 13, Xbox = 14, WindowsBootApplication = 16,
}

/// <summary>What a resource is.</summary>
internal enum PeResourceType
{
    Cursor = 1, Bitmap = 2, Icon = 3, Menu = 4, Dialog = 5, StringTable = 6, FontDirectory = 7, Font = 8, Accelerators = 9, RawData = 10, MessageTable = 11,
    CursorGroup = 12, IconGroup = 14, Version = 16, DialogInclude = 17, PlugAndPlay = 19, VirtualDevice = 20, AnimatedCursor = 21, AnimatedIcon = 22,
    Html = 23, Manifest = 24,
}

/// <summary>An entry of the debug directory that is named by words; the others go by the names of formats.</summary>
internal enum PeDebugType
{
    Misc = 4, Exception = 5, Fixup = 6, OmapToSource = 7, OmapFromSource = 8, VcFeature = 12, Pogo = 13, Reproducible = 16, EmbeddedPortablePdb = 17,
    PdbChecksum = 19, ExtendedDllCharacteristics = 20,
}

/// <summary>A flag of the version information.</summary>
internal enum PeVersionFlag { Debug = 0x1, Prerelease = 0x2, Patched = 0x4, PrivateBuild = 0x8, InformationInferred = 0x10, SpecialBuild = 0x20 }

/// <summary>The system that the version information names.</summary>
internal enum PeFileOs
{
    Windows16 = 0x1, Windows32 = 0x4, Dos = 0x10000, Dos16 = 0x10001, Dos32 = 0x10004, WindowsNt = 0x40000, WindowsNt32 = 0x40004,
}

/// <summary>What a driver is for, as the version information says it.</summary>
internal enum PeDriverKind
{
    Unspecified, Printer, Keyboard, Language, Display, Mouse, Network, System, Installable, Sound, Communications, VersionedPrinter = 12,
}

/// <summary>What kind of font a file holds, as the version information says it.</summary>
internal enum PeFontKind { Unspecified, Raster, Vector, TrueType }
