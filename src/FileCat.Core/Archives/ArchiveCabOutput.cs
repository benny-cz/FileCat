namespace FileCat.Core.Archives;

internal sealed record CabOutputHeader(ushort Flags, ushort SetId, ushort ICabinet, ushort CbCFHeader,
    byte CbCFFolder, byte CbCFData, string HeaderReserveSha256);

internal sealed record CabOutputFolderEntry(ushort TypeCompress, int ReserveSourceFolder, int PlannedBlocks);

internal sealed record CabOutputEntry(uint CbFile, uint UoffFolderStart, ushort IFolder,
    ushort Date, ushort Time, ushort Attribs, ReadOnlyMemory<byte> NameBytes);
