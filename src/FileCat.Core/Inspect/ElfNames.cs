namespace FileCat.Core.Inspect;

/// <summary>What an ELF file is, by its header's type and by what its dynamic section says.</summary>
internal enum ElfKind { Relocatable, Executable, PositionIndependent, SharedObject, RunnableSharedObject, CoreDump, Other }

/// <summary>What a symbol names, by the number of the format.</summary>
internal enum ElfSymbolKind { Object = 1, Function = 2, Common = 5, ThreadLocal = 6, IndirectFunction = 10 }

/// <summary>Who sees a symbol, by the number of the format.</summary>
internal enum ElfSymbolBinding { Local = 0, Global = 1, Weak = 2, Unique = 10 }

/// <summary>Where a symbol is when it is in no section, by the section number that the format reserves for it.</summary>
internal enum ElfSymbolPlace { Undefined = 0, Absolute = 0xFFF1, Common = 0xFFF2 }

/// <summary>How a program passes fractional numbers to its functions.</summary>
internal enum ElfFloatAbi { Soft, Hard, Single, Double, Quad }

/// <summary>A protection of the processor that a program's notes ask for.</summary>
internal enum ElfProtection { IndirectBranchTracking, ShadowStack, BranchTargetIdentification, PointerAuthentication }
