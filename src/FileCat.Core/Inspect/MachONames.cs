namespace FileCat.Core.Inspect;

// The numbers are the format's own (mach-o/loader.h, kern/cs_blobs.h).

/// <summary>What a Mach-O file is.</summary>
internal enum MachOFileType
{
    Object = 1, Executable, FixedLibrary, CoreDump, PreloadedExecutable, DynamicLibrary, DynamicLinker, Bundle, StubLibrary, DebugSymbols, KernelExtension,
    FileSet,
}

/// <summary>How a program asks for a library.</summary>
internal enum MachOLibraryLink { Load, Weak = 0x18, ReExport = 0x1F, Lazy = 0x20, Upward = 0x23 }

/// <summary>What a section holds.</summary>
internal enum MachOSectionType
{
    Regular, ZeroFill, CStrings, FourByteLiterals, EightByteLiterals, LiteralPointers, NonLazySymbolPointers, LazySymbolPointers, SymbolStubs, Initializers,
    Terminators, Coalesced, LargeZeroFill, Interposing, SixteenByteLiterals, DTrace, LazyDylibPointers, ThreadLocalData, ThreadLocalZeroFill,
    ThreadLocalVariables, ThreadLocalPointers, ThreadLocalInitializers, InitializerOffsets,
}

/// <summary>A property of a segment.</summary>
internal enum MachOSegmentFlag { HighVm = 0x1, FixedVmLibrary = 0x2, NoRelocations = 0x4, Protected = 0x8, ReadOnlyAfterFixups = 0x10 }

/// <summary>A property of a section.</summary>
internal enum MachOSectionAttribute : uint
{
    InstructionsOnly = 0x80000000, SomeInstructions = 0x400, Debug = 0x02000000, SelfModifying = 0x04000000, NoDeadStrip = 0x10000000,
}

/// <summary>A flag of a code signature.</summary>
internal enum MachOSigningFlag
{
    AdHoc = 0x2, GetTaskAllow = 0x4, Installer = 0x8, ForcedLibraryValidation = 0x10, Hard = 0x100, Kill = 0x200, CheckExpiration = 0x400, Restrict = 0x800,
    Enforcement = 0x1000, LibraryValidation = 0x2000, HardenedRuntime = 0x10000, LinkerSigned = 0x20000,
}
