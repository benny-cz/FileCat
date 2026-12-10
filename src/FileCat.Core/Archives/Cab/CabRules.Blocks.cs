using System.Buffers.Binary;

namespace FileCat.Core.Archives.Cab;

internal sealed record CabBlockFacts(IReadOnlyList<long> FolderUncompressed, IReadOnlyList<long> FolderDataBytes,
    IReadOnlyList<int> FolderOversizedBlocks);

internal readonly record struct CabBlockHeader(uint Checksum, ushort Packed, ushort Plain)
{
    internal static CabBlockHeader Read(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(bytes), BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]),
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]));
}

internal static partial class CabRules
{
    internal const int CancelEveryRecords = 4096; // C-CAB-CANCEL-RECORDS

    internal static CabFinding? ClassifyBlocks(ICabSource source, CabHeader header, CancellationToken ct, out CabBlockFacts facts)
    {
        ct.ThrowIfCancellationRequested();
        var damaged = DamagedRuns(header, source.Length, out var runEnds);
        int folderCount = header.Folders.Count;
        var uncompressed = new long[folderCount];
        var dataBytes = new long[folderCount];
        var oversizedBlocks = new int[folderCount];
        facts = new(uncompressed, dataBytes, oversizedBlocks);

        var buffer = new CabReadBuffer(source);
        int headerBytes = CabFormat.DataHeaderBytes + header.CbCFData;
        long expectedStart = header.FileTableEnd;
        int lastWithData = -1, records = 0;
        int damagedRun = -1, cutRecord = -1, invalidPlain = -1, storedSizeMismatch = -1;
        int nonContiguousRun = -1, shortFrame = -1, oversized = -1;
        for (int i = 0; i < folderCount; i++)
        {
            if (i % CabHeader.CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
            var folder = header.Folders[i];
            if (damaged[i])
            {
                if (damagedRun < 0) damagedRun = i;
                continue;
            }
            long start = folder.CoffCabStart;
            if (start != expectedStart && nonContiguousRun < 0) nonContiguousRun = i;
            if (folder.CCFData == 0) continue;

            long position = start, end = runEnds[i];
            int fdiLimit = CabFormat.FdiBlockLimit(folder.TypeCompress);
            bool stored = CabFormat.Method(folder.TypeCompress) == 0;
            for (int block = 0; block < folder.CCFData; block++)
            {
                if (records++ % CancelEveryRecords == 0) ct.ThrowIfCancellationRequested();
                if (headerBytes > end - position)
                {
                    if (cutRecord < 0) cutRecord = i;
                    break;
                }
                var record = CabBlockHeader.Read(buffer.At(position, CabFormat.DataHeaderBytes, end));
                int bytes = headerBytes + record.Packed;
                if (bytes > end - position)
                {
                    if (cutRecord < 0) cutRecord = i;
                    break;
                }
                if (record.Plain is 0 or > CabFormat.FrameBytes && invalidPlain < 0) invalidPlain = i;
                if (stored && record.Packed != record.Plain && storedSizeMismatch < 0) storedSizeMismatch = i;
                if (block != folder.CCFData - 1 && record.Plain < CabFormat.FrameBytes && shortFrame < 0) shortFrame = i;
                if (record.Packed > fdiLimit)
                {
                    oversizedBlocks[i]++;
                    if (oversized < 0) oversized = i;
                }
                uncompressed[i] += record.Plain;
                position += bytes;
            }
            dataBytes[i] = position - start;
            expectedStart = position;
            lastWithData = i;
        }
        if (damagedRun >= 0) return new(CabRefusal.InvalidArchive, damagedRun, -1);
        if (cutRecord >= 0) return new(CabRefusal.InvalidArchive, cutRecord, -1);
        if (invalidPlain >= 0) return new(CabRefusal.InvalidArchive, invalidPlain, -1);
        if (storedSizeMismatch >= 0) return new(CabRefusal.InvalidArchive, storedSizeMismatch, -1);

        var lastFileEnd = new long[folderCount];
        for (int i = 0; i < header.Files.Count; i++)
        {
            if (i % CabHeader.CancelEveryEntries == 0) ct.ThrowIfCancellationRequested();
            var entry = header.Files[i];
            if (entry.IFolder >= folderCount) continue;
            long end = (long)entry.UoffFolderStart + entry.CbFile;
            if (end > uncompressed[entry.IFolder]) return new(CabRefusal.InvalidArchive, entry.IFolder, i);
            lastFileEnd[entry.IFolder] = Math.Max(lastFileEnd[entry.IFolder], end);
        }

        if (nonContiguousRun >= 0) return new(CabRefusal.NonStandardLayout, nonContiguousRun, -1);
        if (expectedStart != header.CbCabinet) return new(CabRefusal.NonStandardLayout, lastWithData, -1);
        if (shortFrame >= 0) return new(CabRefusal.NonStandardLayout, shortFrame, -1);
        if (oversized >= 0) return new(CabRefusal.OversizedBlock, oversized, -1);
        for (int i = 0; i < folderCount; i++)
            if (uncompressed[i] > lastFileEnd[i]) return new(CabRefusal.UnownedBytes, i, -1);
        return null;
    }
}
