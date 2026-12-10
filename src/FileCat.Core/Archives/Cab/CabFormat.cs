namespace FileCat.Core.Archives.Cab;

internal static class CabFormat
{
    internal const int HeaderBytes = 36; // C-CAB-HEADER
    internal const int MaxCabinetBytes = 0x7fff_ffff; // C-CAB-MAX
    internal const int MaxFolderBytes = 0x7fff_8000; // C-CAB-FOLDER-MAX
    internal const int MaxFiles = 65535; // C-CAB-FILES
    internal const int MaxWritableFolders = 1024; // C-CAB-FOLDERS-WRITE
    internal const int MaxNameBytes = 255; // C-CAB-NAME
    internal const int FrameBytes = 32768; // C-CAB-FRAME
    internal const int MaxStoredBlock = 32768; // C-CAB-BLOCK-STORED
    internal const int MaxMszipBlock = 32780; // C-CAB-BLOCK-MSZIP
    internal const int MaxLzxBlock = 38912; // C-CAB-BLOCK-LZX
    internal const int MaxQuantumBlock = 43008; // C-CAB-BLOCK-QTM
    internal const int MaxReadBlock = 65535; // C-CAB-BLOCK-READ
    internal const int MaxHeaderReserve = 60000; // C-CAB-RESERVE-MAX
    internal const int MaxFolderReserve = 255; // C-CAB-RESERVE-MAX
    internal const int MaxDataReserve = 255; // C-CAB-RESERVE-MAX
    internal const int ReadBufferBytes = ArchiveIoAuthority.MaximumReadBytes; // C-CAB-READ-BUFFER

    internal const ushort HasPrevious = 1, HasNext = 2, HasReserve = 4;
    internal const ushort FromPrevious = 0xfffd, ToNext = 0xfffe, Continued = 0xffff;
    internal const ushort ReadOnly = 0x01, Hidden = 0x02, System = 0x04, Archive = 0x20, Execute = 0x40, Utf8Name = 0x80;
    internal const ushort KnownAttributes = ReadOnly | Hidden | System | Archive | Execute | Utf8Name;
    internal const int FolderEntryBytes = 8, FileEntryBytes = 16, DataHeaderBytes = 8;

    internal static int Method(ushort typeCompress) => typeCompress & 15;
    internal static int Window(ushort typeCompress) => (typeCompress >> 8) & 31;
    internal static int QuantumLevel(ushort typeCompress) => (typeCompress >> 4) & 15;
    internal static int FdiBlockLimit(ushort typeCompress) => Method(typeCompress) switch
    {
        0 => MaxStoredBlock,
        1 => MaxMszipBlock,
        2 => MaxQuantumBlock,
        3 => MaxLzxBlock,
        _ => MaxReadBlock,
    };
    internal static int ReservedCompressionBits(ushort typeCompress) => (typeCompress & 15) switch
    {
        2 => typeCompress & 0xe000,
        3 => typeCompress & 0xe0f0,
        _ => typeCompress & 0xfff0,
    };
}

internal interface ICabSource
{
    long Length { get; }
    void ReadExactly(long offset, Span<byte> buffer);
}
