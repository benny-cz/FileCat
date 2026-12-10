using System.Buffers.Binary;
using System.Security.Cryptography;
using FileCat.Core.Archives;
using FileCat.Core.Archives.Cab;

namespace FileCat.Archives.Writing;

/// <summary>Sequential standard-layout CAB writer with one bounded header/table backpatch.</summary>
internal sealed class CabArchiveWriter
{
    private readonly Stream stage;
    private readonly CabOutputHeader header;
    private readonly IReadOnlyList<CabOutputFolderEntry> folders;
    private readonly IReadOnlyList<CabOutputEntry> files;
    private readonly CabHeader? sourceHeader;
    private readonly CancellationToken ct;
    private readonly byte[] headerReserve;
    private readonly byte[][] folderReserves;
    private readonly long[] starts;
    private readonly int[] written;
    private readonly long[] plain;
    private readonly long[] expectedPlain;
    private readonly int headerBytes, folderTableBytes;
    private int nextFolder, activeFolder = -1;
    private bool tablesWritten, completed;

    internal CabArchiveWriter(Stream stage, CabOutputHeader header, IReadOnlyList<CabOutputFolderEntry> folders,
        IReadOnlyList<CabOutputEntry> files, CabHeader? pinnedSourceHeader, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(files);
        this.stage = stage;
        this.header = header;
        this.folders = folders;
        this.files = files;
        sourceHeader = pinnedSourceHeader;
        this.ct = ct;
        if (!stage.CanWrite || !stage.CanSeek || stage.Position != 0 || stage.Length != 0 ||
            folders.Count > CabFormat.MaxWritableFolders || files.Count > CabFormat.MaxFiles ||
            header.Flags is not (0 or CabFormat.HasReserve) ||
            header.Flags == 0 && (header.CbCFHeader != 0 || header.CbCFFolder != 0 || header.CbCFData != 0) ||
            header.CbCFHeader > CabFormat.MaxHeaderReserve)
            throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB output layout is invalid.");
        ArchiveWritePolicy.ValidateDigest(header.HeaderReserveSha256);
        if (header.CbCFHeader != 0)
        {
            if (sourceHeader is null || sourceHeader.HeaderReserve.Length != header.CbCFHeader ||
                Convert.ToHexString(SHA256.HashData(sourceHeader.HeaderReserve.Span)) != header.HeaderReserveSha256)
                throw new ArchiveWriteException(ArchiveWriteReason.SourceChanged, "The CAB header reserve changed.");
            headerReserve = sourceHeader.HeaderReserve.ToArray();
        }
        else
        {
            if (header.HeaderReserveSha256 != Convert.ToHexString(SHA256.HashData([])))
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB header reserve digest is invalid.");
            headerReserve = [];
        }
        headerBytes = CabFormat.HeaderBytes + (header.Flags == CabFormat.HasReserve ? 4 + header.CbCFHeader : 0);
        folderTableBytes = checked(folders.Count * (CabFormat.FolderEntryBytes + header.CbCFFolder));
        folderReserves = new byte[folders.Count][];
        starts = new long[folders.Count];
        written = new int[folders.Count];
        plain = new long[folders.Count];
        expectedPlain = new long[folders.Count];
        for (int i = 0; i < folders.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var folder = folders[i];
            if (folder.PlannedBlocks is < 0 or > ushort.MaxValue ||
                CabFormat.Method(folder.TypeCompress) is > 3 or 2 ||
                CabFormat.ReservedCompressionBits(folder.TypeCompress) != 0 ||
                CabFormat.Method(folder.TypeCompress) == 3 && CabFormat.Window(folder.TypeCompress) is < 15 or > 21)
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB output folder is invalid.");
            if (header.CbCFFolder == 0)
            {
                if (folder.ReserveSourceFolder != -1)
                    throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB folder reserve mapping is invalid.");
                folderReserves[i] = [];
            }
            else
            {
                if (sourceHeader is null || folder.ReserveSourceFolder < 0 ||
                    folder.ReserveSourceFolder >= sourceHeader.Folders.Count ||
                    sourceHeader.Folders[folder.ReserveSourceFolder].Reserve.Length != header.CbCFFolder)
                    throw new ArchiveWriteException(ArchiveWriteReason.SourceChanged, "The CAB folder reserve changed.");
                folderReserves[i] = sourceHeader.Folders[folder.ReserveSourceFolder].Reserve.ToArray();
            }
        }
        int fileAt = 0;
        for (int i = 0; i < folders.Count; i++)
        {
            long offset = 0;
            while (fileAt < files.Count && files[fileAt].IFolder == i)
            {
                var file = files[fileAt++];
                if (file.NameBytes.Length is < 1 or > CabFormat.MaxNameBytes ||
                    file.NameBytes.Span.Contains((byte)0) || file.UoffFolderStart != offset ||
                    file.CbFile > CabFormat.MaxFolderBytes)
                    throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB output file table is invalid.");
                offset += file.CbFile;
                if (offset > CabFormat.MaxFolderBytes)
                    throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB output folder is too large.");
            }
            if (folders[i].PlannedBlocks != (offset + CabFormat.FrameBytes - 1) / CabFormat.FrameBytes)
                throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB output block count is invalid.");
            expectedPlain[i] = offset;
        }
        if (fileAt != files.Count)
            throw new ArchiveWriteException(ArchiveWriteReason.InvalidRequest, "The CAB output files are not grouped by folder.");
    }

    internal void WriteTables()
    {
        if (tablesWritten || completed) throw new InvalidOperationException("The CAB tables were already written.");
        ct.ThrowIfCancellationRequested();
        WriteHeader(0);
        WriteFolderTable();
        Span<byte> row = stackalloc byte[CabFormat.FileEntryBytes];
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteUInt32LittleEndian(row, file.CbFile);
            BinaryPrimitives.WriteUInt32LittleEndian(row[4..], file.UoffFolderStart);
            BinaryPrimitives.WriteUInt16LittleEndian(row[8..], file.IFolder);
            BinaryPrimitives.WriteUInt16LittleEndian(row[10..], file.Date);
            BinaryPrimitives.WriteUInt16LittleEndian(row[12..], file.Time);
            BinaryPrimitives.WriteUInt16LittleEndian(row[14..], file.Attribs);
            stage.Write(row);
            stage.Write(file.NameBytes.Span);
            stage.WriteByte(0);
        }
        tablesWritten = true;
    }

    internal void BeginFolder(int index)
    {
        if (!tablesWritten || completed || activeFolder >= 0 || index != nextFolder)
            throw new InvalidOperationException("CAB folders must be written once in table order.");
        ct.ThrowIfCancellationRequested();
        starts[index] = stage.Position;
        activeFolder = index;
    }

    internal void WriteRawRecord(ReadOnlySpan<byte> record)
    {
        int index = Active();
        int headerSize = CabFormat.DataHeaderBytes + header.CbCFData;
        if (record.Length < headerSize) throw new InvalidOperationException("The raw CAB block is incomplete.");
        var block = CabBlockHeader.Read(record);
        if (record.Length != headerSize + block.Packed || block.Packed is < 1 ||
            block.Packed > CabFormat.FdiBlockLimit(folders[index].TypeCompress))
            throw new InvalidOperationException("The raw CAB block has an invalid length.");
        WriteRecord(record, block.Plain);
    }

    internal void WriteBlock(ReadOnlySpan<byte> payload, int cbUncomp)
    {
        int index = Active();
        if (header.CbCFData != 0)
            throw new InvalidOperationException("An encoded CAB block cannot carry a data reserve.");
        if (payload.Length is < 1 or > ushort.MaxValue ||
            payload.Length > CabFormat.FdiBlockLimit(folders[index].TypeCompress) ||
            cbUncomp is < 1 or > CabFormat.FrameBytes ||
            CabFormat.Method(folders[index].TypeCompress) == 0 && payload.Length != cbUncomp)
            throw new InvalidOperationException("The encoded CAB block size is invalid.");
        Span<byte> row = stackalloc byte[CabFormat.DataHeaderBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(row[4..], (ushort)payload.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(row[6..], (ushort)cbUncomp);
        BinaryPrimitives.WriteUInt32LittleEndian(row, CabChecksum.Compute(row[4..], payload));
        WriteRecord(row, cbUncomp);
        stage.Write(payload);
    }

    internal void EndFolder()
    {
        int index = Active();
        if (written[index] != folders[index].PlannedBlocks || plain[index] != expectedPlain[index] ||
            plain[index] > CabFormat.MaxFolderBytes)
            throw new InvalidOperationException("The CAB folder block count does not match its plan.");
        activeFolder = -1;
        nextFolder++;
    }

    internal long Complete()
    {
        if (!tablesWritten || completed || activeFolder >= 0 || nextFolder != folders.Count)
            throw new InvalidOperationException("The CAB output is incomplete.");
        ct.ThrowIfCancellationRequested();
        long length = stage.Position;
        if (length > CabFormat.MaxCabinetBytes) throw ArchiveWriteBudget.Limit();
        stage.Position = 0;
        WriteHeader(checked((uint)length));
        WriteFolderTable();
        stage.Position = length;
        completed = true;
        return length;
    }

    private int Active()
    {
        if (!tablesWritten || completed || activeFolder < 0)
            throw new InvalidOperationException("No CAB folder is active.");
        ct.ThrowIfCancellationRequested();
        return activeFolder;
    }

    private void WriteRecord(ReadOnlySpan<byte> record, int plainBytes)
    {
        int index = activeFolder;
        if (written[index] >= folders[index].PlannedBlocks || plainBytes is < 1 or > CabFormat.FrameBytes ||
            written[index] < folders[index].PlannedBlocks - 1 && plainBytes != CabFormat.FrameBytes)
            throw new InvalidOperationException("The CAB folder frame sequence is invalid.");
        plain[index] += plainBytes;
        if (plain[index] > CabFormat.MaxFolderBytes)
            throw new InvalidOperationException("The CAB folder is too large.");
        stage.Write(record);
        written[index]++;
    }

    private void WriteHeader(uint cabinetBytes)
    {
        Span<byte> row = stackalloc byte[CabFormat.HeaderBytes];
        row.Clear();
        "MSCF"u8.CopyTo(row);
        BinaryPrimitives.WriteUInt32LittleEndian(row[8..], cabinetBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(row[16..], checked((uint)(headerBytes + folderTableBytes)));
        row[24] = 3; row[25] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(row[26..], (ushort)folders.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(row[28..], (ushort)files.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(row[30..], header.Flags);
        BinaryPrimitives.WriteUInt16LittleEndian(row[32..], header.SetId);
        BinaryPrimitives.WriteUInt16LittleEndian(row[34..], header.ICabinet);
        stage.Write(row);
        if (header.Flags == CabFormat.HasReserve)
        {
            Span<byte> sizes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(sizes, header.CbCFHeader);
            sizes[2] = header.CbCFFolder; sizes[3] = header.CbCFData;
            stage.Write(sizes);
            if (headerReserve.Length != 0) stage.Write(headerReserve);
        }
    }

    private void WriteFolderTable()
    {
        Span<byte> row = stackalloc byte[CabFormat.FolderEntryBytes];
        for (int i = 0; i < folders.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            row.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(row, checked((uint)starts[i]));
            BinaryPrimitives.WriteUInt16LittleEndian(row[4..], checked((ushort)written[i]));
            BinaryPrimitives.WriteUInt16LittleEndian(row[6..], folders[i].TypeCompress);
            stage.Write(row);
            if (folderReserves[i].Length != 0) stage.Write(folderReserves[i]);
        }
    }
}
